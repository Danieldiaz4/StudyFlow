using System.Globalization;
using StudyFlow.Dialogs;
using StudyFlow.Helpers;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// Sonido de fondo en la pantalla de sesión (parte de <see cref="SessionViewModel"/>): qué suena, su volumen y el aviso si no
/// se puede reproducir. Lo guarda y lo hace sonar <see cref="BackgroundSoundService"/>.
/// </summary>
public sealed class BackgroundSoundModel : ObservableObject
{
    private readonly BackgroundSoundService? _service;
    private readonly IDialogService _dialogs;
    private readonly IFilePicker? _filePicker;
    private SynchronizationContext? _uiContext;

    /// <param name="service">Sin él (o en una plataforma sin sonido de fondo) no se muestra nada.</param>
    public BackgroundSoundModel(BackgroundSoundService? service, IDialogService dialogs, IFilePicker? filePicker, Func<Exception, Task> onError)
    {
        _service = service;
        _dialogs = dialogs;
        _filePicker = filePicker;
        ChooseCommand = new AsyncRelayCommand(ChooseAsync, onError);
        ToggleCommand = new RelayCommand(() =>
        {
            if (!HasSound) return;
            _service!.IsStopped = !_service.IsStopped;
            NotifyStopped();
        });
    }

    public bool IsSupported => _service?.IsSupported == true;
    public AsyncRelayCommand ChooseCommand { get; }
    /// <summary>Para el fondo o lo vuelve a poner, sin cambiar lo elegido ni la sesión.</summary>
    public RelayCommand ToggleCommand { get; }
    /// <summary>«Parar» o «Poner».</summary>
    public string ToggleText => _service?.IsStopped == true ? AppResources.BackgroundSound_Play : AppResources.BackgroundSound_Stop;
    public string ToggleDescription => _service?.IsStopped == true ? AppResources.BackgroundSound_PlayDescription : AppResources.BackgroundSound_StopDescription;
    public bool HasSound => IsSupported && _service!.Sound != BackgroundSound.None;
    /// <summary>«Sin sonido de fondo» o «Sonido de fondo · Lluvia».</summary>
    public string Summary => HasSound
        ? string.Format(CultureInfo.CurrentCulture, AppResources.BackgroundSound_Summary, Label(_service!.Sound))
        : AppResources.BackgroundSound_None;

    /// <summary>De 0 a 100. Se guarda de 5 en 5 para no escribir en cada paso al arrastrar.</summary>
    public double Volume
    {
        get => _service?.Volume ?? SoundSettingsService.DefaultBackgroundVolume;
        set
        {
            var rounded = (int)Math.Round(value / 5) * 5;
            if (_service is null || rounded == _service.Volume) return;
            _service.Volume = rounded;
            if (_service.IsStopped)
            {
                _service.IsStopped = false;
                NotifyStopped();
            }
            // Sin notificar Volume: movería el control mientras se arrastra o con las flechas del teclado.
            OnPropertyChanged(nameof(VolumeLabel));
        }
    }
    public string VolumeLabel => string.Format(CultureInfo.CurrentCulture, AppResources.Profile_VolumeValue, (int)Volume);

    /// <summary>Por qué no suena; vacío si no hay ningún problema.</summary>
    public string Problem => _service?.Problem switch
    {
        BackgroundSoundProblem.FileMissing => string.Format(CultureInfo.CurrentCulture, AppResources.BackgroundSound_FileMissing, _service.FileName),
        BackgroundSoundProblem.Unplayable => string.Format(CultureInfo.CurrentCulture, AppResources.BackgroundSound_Unplayable, Label(_service.Sound)),
        _ => string.Empty
    };
    public bool HasProblem => Problem.Length > 0;

    /// <summary>La pantalla de sesión se ve: desde ahora puede sonar.</summary>
    public void Enter()
    {
        if (!IsSupported) return;
        _uiContext = SynchronizationContext.Current;
        _service!.ProblemChanged -= OnProblemChanged;
        _service.ProblemChanged += OnProblemChanged;
        _service.Enter(this);
        // Otra pantalla de sesión pudo cambiarlo.
        NotifySound();
    }

    /// <summary>Otra vista de la sesión pasa a verse (el enfoque o la normal): su control toma el volumen actual.</summary>
    public void Refresh()
    {
        if (IsSupported) NotifySound();
    }

    public void Leave()
    {
        if (!IsSupported) return;
        _service!.ProblemChanged -= OnProblemChanged;
        _service.Leave(this);
    }

    private async Task ChooseAsync()
    {
        if (!IsSupported) return;
        BackgroundSound[] generated = [BackgroundSound.Rain, BackgroundSound.Nature];
        // El último archivo sigue en la lista para volver a él sin buscarlo.
        var file = _service!.FileName.Length > 0 ? Label(BackgroundSound.File) : null;
        var pick = AppResources.BackgroundSound_ChooseFile;
        var choice = await _dialogs.ChooseAsync(AppResources.BackgroundSound_Title, AppResources.Common_Cancel, null,
            [AppResources.BackgroundSound_None, .. generated.Select(Label), .. file is null ? Array.Empty<string>() : [file], pick]);
        if (choice is null) return;
        if (choice == pick)
        {
            if (_filePicker is null || await _filePicker.PickAsync(PickOptions) is not { FullPath.Length: > 0 } picked) return;
            _service.Select(BackgroundSound.File, picked.FullPath);
        }
        else if (choice == AppResources.BackgroundSound_None) _service.Select(BackgroundSound.None);
        else if (choice == file) _service.Select(BackgroundSound.File);
        else _service.Select(generated.First(sound => Label(sound) == choice));
        NotifySound();
    }

    private static PickOptions PickOptions => new()
    {
        PickerTitle = AppResources.BackgroundSound_ChooseFile,
        // Solo se ofrece en Windows: los formatos que lee sin añadidos.
        FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            [DevicePlatform.WinUI] = new[] { ".mp3", ".m4a", ".aac", ".wav", ".wma", ".flac" }
        })
    };

    private string Label(BackgroundSound sound) => sound switch
    {
        BackgroundSound.Rain => AppResources.BackgroundSound_Rain,
        BackgroundSound.Nature => AppResources.BackgroundSound_Nature,
        BackgroundSound.File => string.Format(CultureInfo.CurrentCulture, AppResources.BackgroundSound_File, _service!.FileName),
        _ => AppResources.BackgroundSound_None
    };

    private void NotifySound()
    {
        OnPropertyChanged(nameof(HasSound));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Volume));
        OnPropertyChanged(nameof(VolumeLabel));
        NotifyStopped();
        NotifyProblem();
    }

    private void NotifyStopped()
    {
        OnPropertyChanged(nameof(ToggleText));
        OnPropertyChanged(nameof(ToggleDescription));
    }

    // Llega desde los hilos del audio.
    private void OnProblemChanged(object? sender, EventArgs e)
    {
        if (_uiContext is null || SynchronizationContext.Current == _uiContext) NotifyProblem();
        else _uiContext.Post(static state => ((BackgroundSoundModel)state!).NotifyProblem(), this);
    }

    private void NotifyProblem()
    {
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(HasProblem));
    }
}
