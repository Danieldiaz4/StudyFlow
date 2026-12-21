namespace StudyFlow.Tests.Fakes;

/// <summary>Sustituye al portapapeles del sistema: guarda el último texto escrito. <see cref="Error"/> simula un fallo.</summary>
public sealed class FakeClipboard : IClipboard
{
    public string? Text { get; private set; }
    public Exception? Error { get; set; }
    public List<string?> Writes { get; } = [];

    public bool HasText => !string.IsNullOrEmpty(Text);

    public event EventHandler<EventArgs>? ClipboardContentChanged
    {
        add { }
        remove { }
    }

    public Task<string?> GetTextAsync() => Task.FromResult(Text);

    public Task SetTextAsync(string? text)
    {
        if (Error is not null) return Task.FromException(Error);
        Writes.Add(text);
        Text = text;
        return Task.CompletedTask;
    }
}

/// <summary>Sustituye a <c>Share.Default</c> para texto: guarda las peticiones. <see cref="Error"/> simula un fallo.</summary>
public sealed class FakeTextShare : IShare
{
    public List<ShareTextRequest> Requests { get; } = [];
    public Exception? Error { get; set; }

    public Task RequestAsync(ShareTextRequest request)
    {
        if (Error is not null) throw Error;
        Requests.Add(request);
        return Task.CompletedTask;
    }

    public Task RequestAsync(ShareFileRequest request) => throw new NotSupportedException();

    public Task RequestAsync(ShareMultipleFilesRequest request) => throw new NotSupportedException();
}
