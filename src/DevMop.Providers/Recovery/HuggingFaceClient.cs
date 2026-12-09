using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using DevMop.Application.Contracts;
using DevMop.Application.Recovery;

namespace DevMop.Providers.Recovery;

/// <summary>Reads file metadata and streams downloads from the Hub using validated HTTPS references.</summary>
public sealed class HuggingFaceClient(HttpClient http, Func<string?>? token = null) : IModelRepositoryClient
{
    private const int MaxRedirects = 5;

    public static HttpClient CreateHttpClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    }) { Timeout = TimeSpan.FromSeconds(30) };

    public async ValueTask<Outcome<RemoteModelEvidence>> ResolveAsync(ModelSourceReference source,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var validated = ModelSourceDiscovery.Validate(source);
        if (!validated.IsSuccess) return Outcome<RemoteModelEvidence>.Failure(validated.Error!.Code);
        var target = validated.Value!;
        var url = ResolveUri(target);
        var sent = await SendAsync(HttpMethod.Head, url, authenticate: true, cancellationToken);
        if (!sent.IsSuccess) return Outcome<RemoteModelEvidence>.Failure(sent.Error!.Code);
        using var response = sent.Value!;
        if (!response.IsSuccessStatusCode && !IsRedirect(response.StatusCode))
            return Outcome<RemoteModelEvidence>.Failure(Map(response.StatusCode));
        if (IsRedirect(response.StatusCode) && !TryRedirect(url, response, out _))
            return Outcome<RemoteModelEvidence>.Failure(ApplicationErrorCode.SafetyBlocked);

        var commit = Header(response, "X-Repo-Commit");
        if (!RecoveryPath.IsCommit(commit) || (RecoveryPath.IsCommit(target.Revision) &&
            !target.Revision.Equals(commit, StringComparison.OrdinalIgnoreCase)))
            return Outcome<RemoteModelEvidence>.Failure(ApplicationErrorCode.StaleState);
        var linkedHash = Header(response, "X-Linked-Etag");
        var hash = linkedHash?.Trim('"') ?? (response.Headers.ETag is { IsWeak: false } etag ? etag.Tag.Trim('"') : null);
        if (hash is not { Length: 64 } || !hash.All(Uri.IsHexDigit)) hash = null;
        long? size = long.TryParse(Header(response, "X-Linked-Size"), NumberStyles.None, CultureInfo.InvariantCulture,
                out var parsedSize) ? parsedSize : response.IsSuccessStatusCode ? response.Content.Headers.ContentLength : null;
        cancellationToken.ThrowIfCancellationRequested();

        return Outcome<RemoteModelEvidence>.Success(new RemoteModelEvidence(target.Repository, commit!.ToLowerInvariant(),
            target.RemoteFileName, size, hash?.ToLowerInvariant()));
    }

    public async ValueTask<Outcome<Stream>> OpenDownloadAsync(ModelSourceReference source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var validated = ModelSourceDiscovery.Validate(source);
        if (!validated.IsSuccess || !RecoveryPath.IsCommit(validated.Value!.Revision))
            return Outcome<Stream>.Failure(ApplicationErrorCode.InvalidInput);
        var url = ResolveUri(validated.Value!);
        for (var attempt = 0; attempt <= MaxRedirects; attempt++)
        {
            var sent = await SendAsync(HttpMethod.Get, url, authenticate: attempt == 0, cancellationToken);
            if (!sent.IsSuccess) return Outcome<Stream>.Failure(sent.Error!.Code);
            var response = sent.Value!;
            if (response.StatusCode == HttpStatusCode.OK)
            {
                try
                {
                    var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                    return Outcome<Stream>.Success(new ResponseStream(response, stream));
                }
                catch (OperationCanceledException) { response.Dispose(); throw; }
                catch (Exception exception) when (exception is HttpRequestException or IOException)
                {
                    response.Dispose();
                    return Outcome<Stream>.Failure(ApplicationErrorCode.IoFailure);
                }
            }
            using (response)
            {
                if (!IsRedirect(response.StatusCode)) return Outcome<Stream>.Failure(Map(response.StatusCode));
                if (!TryRedirect(url, response, out var next)) return Outcome<Stream>.Failure(ApplicationErrorCode.SafetyBlocked);
                url = next!;
            }
        }
        return Outcome<Stream>.Failure(ApplicationErrorCode.Unavailable);
    }

    public static Uri ResolveUri(ModelSourceReference source) => new(
        $"{source.Repository.AbsoluteUri.TrimEnd('/')}/resolve/{Uri.EscapeDataString(source.Revision)}/" +
        string.Join('/', source.RemoteFileName.Split('/').Select(Uri.EscapeDataString)));

    private async ValueTask<Outcome<HttpResponseMessage>> SendAsync(HttpMethod method, Uri url, bool authenticate,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
        if (authenticate && url.Host == "huggingface.co" && token?.Invoke() is { } value)
        {
            if (value.Length is 0 or > 1024 || value.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
                return Outcome<HttpResponseMessage>.Failure(ApplicationErrorCode.InvalidInput);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", value);
        }

        try
        {
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var actual = response.RequestMessage?.RequestUri;
            if (actual is not null && actual != url)
            {
                response.Dispose();
                return Outcome<HttpResponseMessage>.Failure(ApplicationErrorCode.SafetyBlocked);
            }
            return Outcome<HttpResponseMessage>.Success(response);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Outcome<HttpResponseMessage>.Failure(ApplicationErrorCode.Unavailable);
        }
        catch (HttpRequestException)
        {
            return Outcome<HttpResponseMessage>.Failure(ApplicationErrorCode.Unavailable);
        }
    }

    private static bool TryRedirect(Uri current, HttpResponseMessage response, out Uri? next)
    {
        next = null;
        if (response.Headers.Location is not { } location || !Uri.TryCreate(current, location, out next)) return false;
        return next.Scheme == Uri.UriSchemeHttps && next.IsDefaultPort && next.UserInfo.Length == 0 &&
            (next.Host.Equals("huggingface.co", StringComparison.OrdinalIgnoreCase) ||
                next.Host.EndsWith(".hf.co", StringComparison.OrdinalIgnoreCase) ||
                next.Host.EndsWith(".huggingface.co", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsRedirect(HttpStatusCode status) => (int)status is 301 or 302 or 303 or 307 or 308;
    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private static ApplicationErrorCode Map(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => ApplicationErrorCode.AccessDenied,
        HttpStatusCode.NotFound => ApplicationErrorCode.MissingPath,
        _ => ApplicationErrorCode.Unavailable
    };

    private sealed class ResponseStream(HttpResponseMessage response, Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) response.Dispose();
            base.Dispose(disposing);
        }
    }
}
