namespace Meloberry.Gui.Bridge;

public interface IWebMessageTransport
{
    event Action<string>? MessageReceived;
    void PostMessage(string json);
    void PostEvent(string eventName, object? payload);
}

public interface IAssetPreviewHost
{
    string? MapAssetDirectory(string directoryPath);
    string? BuildAssetUrl(string filePath);
    void ClearRegisteredAssets(string? directoryPrefix = null) { }
}

public interface IShellWindowBridge
{
    bool IsMaximized { get; }
    void Minimize();
    bool ToggleMaximize();
    void Close();
    void BeginDragMove();
    void SetTheme(string theme);
    string? ShowOpenFileDialog(string? title, string? filter, string? initialDirectory);
    string? ShowSaveFileDialog(string? title, string? filter, string? defaultFileName, string? initialDirectory);
    string? ShowFolderDialog(string? title);
    bool OpenInExplorer(string path);
    bool OpenFile(string path);
}
