using System.Net;

namespace UpkBridge;

enum Visibility { Unknown, Public, Private }

/// <summary>Finds out who can read a remote, by asking its server for the repository without signing in.</summary>
static class Remotes
{
    /// <summary>Replaceable, so the self-test needs no network.</summary>
    public static Func<string, Visibility> Ask = AskServer;

    /// <summary>Private only when every remote is known to be. No remotes, or no clear answer, is not private.</summary>
    public static Visibility Of(string repo)
    {
        var all = Names(repo).SelectMany(n => Urls(repo, n)).Distinct().Select(Ask).ToList();
        return all.Contains(Visibility.Public) ? Visibility.Public
            : all.Count > 0 && all.All(v => v == Visibility.Private) ? Visibility.Private : Visibility.Unknown;
    }

    public static string[] Names(string repo) => Lines(Guard.Git(repo, "remote"));
    public static string[] Urls(string repo, string name) => Lines(Guard.Git(repo, "remote", "get-url", "--push", "--all", name));
    static string[] Lines(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The address to ask, without any user name or password; null for local folders and unusual addresses.</summary>
    public static Uri? Web(string url)
    {
        if (!url.Contains("://") && url.IndexOf(':') is > 1 and var colon && !url[..colon].Contains('/'))
            url = "ssh://" + url[..colon] + "/" + url[(colon + 1)..].TrimStart('/');        // git@host:owner/name
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http" or "ssh") || u.Host == "") return null;
        var web = new UriBuilder(u.Scheme == "ssh" ? "https" : u.Scheme, u.Host, u.Scheme == "ssh" || u.IsDefaultPort ? -1 : u.Port, u.AbsolutePath.TrimEnd('/'));
        web.Path += "/info/refs";
        web.Query = "service=git-upload-pack";
        return web.Uri;
    }

    static Visibility AskServer(string url)
    {
        if (Web(url) is not { } web) return Visibility.Unknown;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("git/2.0 (upk-bridge)");
            using var answer = http.Send(new HttpRequestMessage(HttpMethod.Get, web), HttpCompletionOption.ResponseHeadersRead);
            return answer.StatusCode switch
            {
                HttpStatusCode.OK when answer.Content.Headers.ContentType?.MediaType == "application/x-git-upload-pack-advertisement" => Visibility.Public,
                HttpStatusCode.Unauthorized or HttpStatusCode.NotFound => Visibility.Private,
                _ => Visibility.Unknown,
            };
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return Visibility.Unknown; }
    }
}
