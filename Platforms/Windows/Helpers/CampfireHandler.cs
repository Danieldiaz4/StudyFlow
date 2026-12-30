using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Handlers;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using StudyFlow.Helpers;
using WinImage = Microsoft.UI.Xaml.Controls.Image;

namespace StudyFlow.Platforms.Windows.Helpers;

/// <summary>
/// Parte nativa de <see cref="CampfireView"/>: tres imágenes superpuestas. La escena con brasas, la misma con el fuego vivo (su
/// opacidad sigue la luz de las llamas) y el fuego, que se simula en segundo plano a 30 fotogramas por segundo.
/// </summary>
public sealed class CampfireHandler() : ViewHandler<CampfireView, Canvas>(CampfireMapper)
{
    private static readonly IPropertyMapper<CampfireView, CampfireHandler> CampfireMapper =
        new PropertyMapper<CampfireView, CampfireHandler>(ViewMapper)
        {
            [nameof(CampfireView.IsBurning)] = static (handler, _) => handler._fire?.Refresh(),
            [nameof(CampfireView.IgnoresReducedMotion)] = static (handler, _) => handler._fire?.Refresh(),
            [nameof(CampfireView.IsOnScreen)] = static (handler, _) => handler._fire?.Refresh(),
        };

    private Fire? _fire;

    protected override Canvas CreatePlatformView() => new() { IsHitTestVisible = false };

    protected override void ConnectHandler(Canvas platformView)
    {
        base.ConnectHandler(platformView);
        _fire = new Fire(platformView, VirtualView, MauiContext?.Services.GetService<ILogger<CampfireHandler>>());
    }

    protected override void DisconnectHandler(Canvas platformView)
    {
        _fire?.Dispose();
        _fire = null;
        base.DisconnectHandler(platformView);
    }

    private sealed partial class Fire : IDisposable
    {
        private const int SceneWidth = 1280, SceneHeight = 720;
        // Unidades de escena que tienen que caber a lo ancho en una ventana estrecha: el círculo de piedras.
        private const double MinVisibleWidth = 7.6;
        // Lo que tarda el fuego en bajar a brasas o en volver.
        private const float LevelSeconds = 2.5f;
        private const float EmberLevel = 0.12f;
        // Lo que se adelanta antes de enseñarlo, para que no empiece apagado.
        private const int WarmUpSteps = 75;

        private readonly Canvas _canvas;
        private readonly CampfireView _view;
        private readonly ILogger? _logger;
        private readonly WinImage _embers = new() { Stretch = Microsoft.UI.Xaml.Media.Stretch.Fill };
        private readonly WinImage _lit = new() { Stretch = Microsoft.UI.Xaml.Media.Stretch.Fill };
        private readonly WinImage _flames = new() { Stretch = Microsoft.UI.Xaml.Media.Stretch.Fill };
        private readonly WriteableBitmap _bitmap = new(FireSimulation.ImageWidth, FireSimulation.ImageHeight);
        private readonly uint[] _pixels = new uint[FireSimulation.ImageWidth * FireSimulation.ImageHeight];
        private readonly DispatcherQueueTimer _timer;
        private FireSimulation? _simulation;
        private bool _isStepping;
        private bool _refreshAgain;
        private bool _isDisposed;

        public Fire(Canvas canvas, CampfireView view, ILogger? logger)
        {
            _canvas = canvas;
            _view = view;
            _logger = logger;
            _flames.Source = _bitmap;
            _canvas.Children.Add(_embers);
            _canvas.Children.Add(_lit);
            _canvas.Children.Add(_flames);
            _canvas.Opacity = 0;
            _canvas.SizeChanged += OnSizeChanged;
            _timer = canvas.DispatcherQueue.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(FireSimulation.StepSeconds);
            _timer.Tick += OnTick;
            _ = PrepareAsync();
        }

        public void Dispose()
        {
            _isDisposed = true;
            _timer.Stop();
            _timer.Tick -= OnTick;
            _canvas.SizeChanged -= OnSizeChanged;
            _canvas.Children.Clear();
        }

        /// <summary>Pone el fuego en marcha, o lo dibuja una vez si no se debe mover.</summary>
        public void Refresh()
        {
            if (_simulation is null || _isDisposed) return;
            if (!_view.IsOnScreen) _timer.Stop();
            else if (_view.ShouldAnimate) _timer.Start();
            else
            {
                _timer.Stop();
                _ = AdvanceAsync(WarmUpSteps, jump: true);
            }
        }

        private float TargetLevel => _view.IsBurning ? 1 : EmberLevel;

        // Pintar la escena lleva cerca de un segundo: va en segundo plano y la hoguera aparece al terminar.
        private async Task PrepareAsync()
        {
            try
            {
                var (embers, lit, mask) = await Task.Run(static () =>
                {
                    var embers = new uint[SceneWidth * SceneHeight];
                    var lit = new uint[SceneWidth * SceneHeight];
                    CampfireScene.Paint(embers, SceneWidth, SceneHeight, 0);
                    CampfireScene.Paint(lit, SceneWidth, SceneHeight, 1);
                    return (embers, lit, CampfireScene.CreateFireMask());
                });
                if (_isDisposed) return;
                _embers.Source = CreateBitmap(embers);
                _lit.Source = CreateBitmap(lit);
                _simulation = new FireSimulation(Random.Shared.Next(), mask);
                await AdvanceAsync(WarmUpSteps, jump: true);
                if (_isDisposed) return;
                _canvas.Opacity = 1;
                Refresh();
            }
            catch (Exception ex)
            {
                // Sin hoguera queda el fondo negro: la sesión y los controles siguen.
                _logger?.LogWarning(ex, "No se pudo preparar la hoguera.");
            }
        }

        private void OnTick(DispatcherQueueTimer sender, object args)
        {
            // Las animaciones del sistema se pueden quitar con la hoguera abierta.
            if (!_view.ShouldAnimate) Refresh();
            // Si un fotograma se retrasa, se salta: no se acumulan.
            else if (!_isStepping) _ = AdvanceAsync(1, jump: false);
        }

        private async Task AdvanceAsync(int steps, bool jump)
        {
            if (_simulation is not { } simulation) return;
            if (_isStepping)
            {
                _refreshAgain |= jump;
                return;
            }
            _isStepping = true;
            try
            {
                var target = TargetLevel;
                await Task.Run(() =>
                {
                    const float change = FireSimulation.StepSeconds / LevelSeconds;
                    if (jump) simulation.Level = target;
                    for (var i = 0; i < steps; i++)
                    {
                        simulation.Level = Math.Clamp(target, simulation.Level - change, simulation.Level + change);
                        simulation.Step();
                    }
                    simulation.Render(_pixels);
                });
                if (_isDisposed) return;
                Copy(_pixels, _bitmap);
                _lit.Opacity = Math.Clamp(simulation.Light, 0, 1);
            }
            catch (Exception ex)
            {
                _timer.Stop();
                _logger?.LogWarning(ex, "Se paró la animación de la hoguera.");
            }
            finally
            {
                _isStepping = false;
            }
            if (!_refreshAgain) return;
            _refreshAgain = false;
            Refresh();
        }

        private static WriteableBitmap CreateBitmap(uint[] pixels)
        {
            var bitmap = new WriteableBitmap(SceneWidth, SceneHeight);
            Copy(pixels, bitmap);
            return bitmap;
        }

        private static void Copy(uint[] pixels, WriteableBitmap bitmap)
        {
            using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(MemoryMarshal.AsBytes(pixels.AsSpan()));
            bitmap.Invalidate();
        }

        // La escena ocupa el alto de la ventana; en una estrecha, lo que haga falta para que quepa el círculo de piedras.
        private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            const double sceneWidth = CampfireScene.Right - CampfireScene.Left, sceneHeight = CampfireScene.Bottom - CampfireScene.Top;
            double width = e.NewSize.Width, height = e.NewSize.Height;
            var unit = Math.Min(height / sceneHeight, width / MinVisibleWidth);
            var left = width / 2 + CampfireScene.Left * unit;
            var top = (height - sceneHeight * unit) / 2;
            Place(_embers, left, top, sceneWidth * unit, sceneHeight * unit);
            Place(_lit, left, top, sceneWidth * unit, sceneHeight * unit);
            Place(_flames, left + (CampfireScene.FireLeft - CampfireScene.Left) * unit, top + (CampfireScene.FireTop - CampfireScene.Top) * unit,
                CampfireScene.FireWidth * unit, CampfireScene.FireHeight * unit);
            // Un Canvas no recorta: en una ventana estrecha la escena sobresale por los lados.
            _canvas.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry { Rect = new(0, 0, width, height) };
        }

        private static void Place(WinImage image, double left, double top, double width, double height)
        {
            Canvas.SetLeft(image, left);
            Canvas.SetTop(image, top);
            image.Width = width;
            image.Height = height;
        }
    }
}
