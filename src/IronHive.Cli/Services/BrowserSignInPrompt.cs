using System.Diagnostics;
using IronHive.Agent.Mcp;

namespace IronHive.Cli.Services;

/// <summary>
/// Shows an MCP server's sign-in page to the person at this terminal: prints the address, and opens it in the default
/// browser unless told not to.
/// </summary>
internal sealed class BrowserSignInPrompt(TextWriter output, bool openBrowser, Func<Uri, bool>? open = null) : IMcpSignInPrompt
{
    private readonly Func<Uri, bool> _open = open ?? OpenInDefaultBrowser;

    public Task ShowAsync(McpSignInRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Only a web page is ever handed to the shell; the agent checks this too, and this is the line that launches.
        var page = request.AuthorizationUri;
        if (!page.IsAbsoluteUri || (page.Scheme != Uri.UriSchemeHttps && page.Scheme != Uri.UriSchemeHttp))
        {
            throw new InvalidOperationException($"MCP server '{request.Plugin}' gave a sign-in address that is not a web page; it was not opened.");
        }

        var opened = openBrowser && _open(page);
        output.WriteLine(opened
            ? $"Sign in to '{request.Plugin}' in the browser window that opened. If none did, open this address:"
            : $"Open this address to sign in to '{request.Plugin}':");
        output.WriteLine(page.AbsoluteUri);
        output.Flush();
        return Task.CompletedTask;
    }

    private static bool OpenInDefaultBrowser(Uri page)
    {
        try
        {
            ProcessStartInfo start;
            if (OperatingSystem.IsWindows())
            {
                start = new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true };
            }
            else
            {
                start = new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { UseShellExecute = false };
                start.ArgumentList.Add(page.AbsoluteUri);
            }

            using var process = Process.Start(start);
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException or FileNotFoundException)
        {
            // No browser to open (a remote shell, a container): the printed address is the way in.
            return false;
        }
    }
}
