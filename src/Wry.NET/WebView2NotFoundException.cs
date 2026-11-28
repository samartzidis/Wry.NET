namespace Wry.NET;

/// <summary>
/// Thrown by <see cref="WryApp.CreateWindow(WryWindow?, WryWindowCreateOptions?, Action{WryWindow}?, Action{string}?)"/>
/// on Windows when the Microsoft Edge WebView2 Runtime, which every window's webview needs, is not installed.
/// </summary>
/// <remarks>
/// The runtime ships with Windows 11 and almost every up-to-date Windows 10, but can be missing on Windows Server,
/// LTSC/IoT editions and stripped-down images. Catch this to tell the user how to get it, for example with a link to
/// <see cref="DownloadUrl"/>, or install it with your app (Microsoft's Evergreen bootstrapper or a Fixed Version runtime).
/// </remarks>
public sealed class WebView2NotFoundException : Exception
{
    /// <summary>Microsoft's download page for the Evergreen WebView2 Runtime bootstrapper.</summary>
    public const string DownloadUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

    public WebView2NotFoundException()
        : base($"The Microsoft Edge WebView2 Runtime is not installed, so no window can be created. Install it from {DownloadUrl}")
    {
    }
}
