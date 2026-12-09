using DevMop.Application.Contracts;
using DevMop.Domain;

namespace DevMop.Application.Recovery;

public enum RestoreScriptFormat { PowerShell, Python }

public static class RestoreScriptGenerator
{
    public static Outcome<string> Generate(RecoveryManifest manifest, RestoreScriptFormat format,
        CancellationToken cancellationToken = default)
    {
        var json = RecoveryManifestCodec.Encode(manifest, cancellationToken);
        if (!json.IsSuccess) return Outcome<string>.Failure(json.Error!.Code);
        if (manifest.Artifacts.Any(artifact => artifact.VerificationStatus != RecoveryVerificationStatus.ContentVerified))
            return Outcome<string>.Failure(ApplicationErrorCode.SafetyBlocked);
        var data = Convert.ToBase64String(json.Value!);
        return format switch
        {
            RestoreScriptFormat.PowerShell => Outcome<string>.Success(PowerShellTemplate.Replace("__MANIFEST__", data, StringComparison.Ordinal)),
            RestoreScriptFormat.Python => Outcome<string>.Success(PythonTemplate.Replace("__MANIFEST__", data, StringComparison.Ordinal)),
            _ => Outcome<string>.Failure(ApplicationErrorCode.InvalidInput)
        };
    }

    private const string PythonTemplate = """
        import argparse
        import base64
        import hashlib
        import json
        import os
        from pathlib import Path
        import stat
        import urllib.error
        import urllib.parse
        import urllib.request
        import uuid

        MANIFEST = json.loads(base64.b64decode("__MANIFEST__"))

        def observe(path):
            info = path.lstat()
            if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & 0x400:
                raise RuntimeError("Link or reparse point in restore path.")
            return info

        def prepare_directory(path, create=False):
            if not path.is_absolute() or ".." in path.parts or (os.name == "nt" and len(path.drive) != 2):
                raise RuntimeError("Choose an absolute local restore directory.")
            observations = []
            for part in [*reversed(path.parents), path]:
                try:
                    info = observe(part)
                except FileNotFoundError:
                    if not create:
                        raise
                    part.mkdir()
                    info = observe(part)
                if not stat.S_ISDIR(info.st_mode):
                    raise RuntimeError("Expected a directory.")
                observations.append((part, info.st_dev, info.st_ino))
            return observations

        def still_same(observations):
            return all((info.st_dev, info.st_ino) == (device, inode)
                       for part, device, inode in observations for info in (observe(part),))

        class NoRedirect(urllib.request.HTTPRedirectHandler):
            def redirect_request(self, req, fp, code, msg, headers, newurl):
                return None

        def download(url):
            opener = urllib.request.build_opener(NoRedirect())
            for attempt in range(6):
                parsed = urllib.parse.urlsplit(url)
                host = parsed.hostname or ""
                if (parsed.scheme != "https" or parsed.port not in (None, 443) or parsed.username is not None
                    or not (host == "huggingface.co" or host.endswith((".hf.co", ".huggingface.co")))):
                    raise RuntimeError("Untrusted download location.")
                headers = {"Accept-Encoding": "identity"}
                token = os.getenv("HF_TOKEN")
                if token and attempt == 0 and host == "huggingface.co":
                    headers["Authorization"] = "Bearer " + token
                try:
                    return opener.open(urllib.request.Request(url, headers=headers), timeout=30)
                except urllib.error.HTTPError as error:
                    with error:
                        if error.code not in (301, 302, 303, 307, 308) or "Location" not in error.headers:
                            raise RuntimeError("Download access failed.") from None
                        url = urllib.parse.urljoin(url, error.headers["Location"])
                except urllib.error.URLError:
                    raise RuntimeError("Download access failed.") from None
            raise RuntimeError("Too many redirects.")

        def restore(root, item):
            destination = root.joinpath(*item["relativeDestination"].split("/"))
            parents = prepare_directory(destination.parent, create=True)
            if os.path.lexists(destination):
                raise RuntimeError("Restore destination already exists.")
            temporary = destination.parent / (".devmop-" + uuid.uuid4().hex + ".partial")
            remote_path = "/".join(urllib.parse.quote(piece, safe="") for piece in item["remoteFileName"].split("/"))
            url = item["repository"].rstrip("/") + "/resolve/" + item["immutableRevision"] + "/" + remote_path
            with temporary.open("xb") as target:
                partial_id = os.fstat(target.fileno())
                try:
                    remaining = item["sizeBytes"]
                    digest = hashlib.sha256()
                    with download(url) as response:
                        while remaining:
                            chunk = response.read(min(remaining, 128 * 1024))
                            if not chunk:
                                raise RuntimeError("Downloaded size does not match.")
                            target.write(chunk)
                            digest.update(chunk)
                            remaining -= len(chunk)
                        if response.read(1) or digest.hexdigest() != item["sha256"]:
                            raise RuntimeError("Downloaded content does not match.")
                    target.flush()
                    os.fsync(target.fileno())
                    target.close()
                    if not still_same(parents):
                        raise RuntimeError("Restore directory changed.")
                    current = observe(temporary)
                    if (current.st_dev, current.st_ino) != (partial_id.st_dev, partial_id.st_ino):
                        raise RuntimeError("Temporary file changed.")
                    os.link(temporary, destination)
                finally:
                    target.close()
                    if still_same(parents):
                        try:
                            current = observe(temporary)
                            if (current.st_dev, current.st_ino) == (partial_id.st_dev, partial_id.st_ino):
                                temporary.unlink()
                        except FileNotFoundError:
                            pass

        def main():
            parser = argparse.ArgumentParser(description="Restore verified DevMop model files without overwrite.")
            parser.add_argument("--root", required=True, type=Path)
            args = parser.parse_args()
            prepare_directory(args.root)
            if os.name == "nt":
                import msvcrt
                state = Path(os.environ["LOCALAPPDATA"]) / "DevMop"
                prepare_directory(state, create=True)
                lock_path = state / "operation.lock"
                if os.path.lexists(lock_path):
                    observe(lock_path)
                with lock_path.open("a+b") as lock:
                    lock.seek(0)
                    msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
                    for item in MANIFEST["artifacts"]:
                        restore(args.root, item)
            else:
                import fcntl
                state = Path(os.getenv("XDG_STATE_HOME", str(Path.home() / ".local" / "state"))) / "devmop"
                prepare_directory(state, create=True)
                lock_path = state / "operation.lock"
                if os.path.lexists(lock_path):
                    observe(lock_path)
                with lock_path.open("a+b") as lock:
                    fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
                    for item in MANIFEST["artifacts"]:
                        restore(args.root, item)

        if __name__ == "__main__":
            main()
        """;

    private const string PowerShellTemplate = """
        #requires -Version 7.0
        param([Parameter(Mandatory)][string] $Root)
        $ErrorActionPreference = 'Stop'
        $manifest = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('__MANIFEST__')) | ConvertFrom-Json

        function Assert-LocalDirectory([string] $Path, [bool] $Create = $false) {
            if (-not [IO.Path]::IsPathFullyQualified($Path)) { throw 'Choose an absolute restore directory.' }
            $full = [IO.Path]::GetFullPath($Path)
            if ($IsWindows -and $full -notmatch '^[A-Za-z]:\\') { throw 'Choose a local drive path.' }
            $chain = [Collections.Generic.Stack[string]]::new()
            $item = [IO.DirectoryInfo]::new($full)
            while ($null -ne $item) {
                $chain.Push($item.FullName)
                $item = $item.Parent
            }
            while ($chain.Count -gt 0) {
                $current = $chain.Pop()
                if ($Create -and -not [IO.Directory]::Exists($current) -and -not [IO.File]::Exists($current)) {
                    [IO.Directory]::CreateDirectory($current) | Out-Null
                }
                $attributes = [IO.File]::GetAttributes($current)
                if (-not ($attributes -band [IO.FileAttributes]::Directory) -or
                    ($attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe restore directory.' }
            }
            return $full
        }

        function Get-Download([Uri] $Url, [Net.Http.HttpClient] $Client) {
            for ($attempt = 0; $attempt -le 5; $attempt++) {
                if ($Url.Scheme -ne 'https' -or -not $Url.IsDefaultPort -or $Url.UserInfo -or
                    ($Url.Host -ne 'huggingface.co' -and -not $Url.Host.EndsWith('.hf.co') -and
                     -not $Url.Host.EndsWith('.huggingface.co'))) { throw 'Untrusted download location.' }
                $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, $Url)
                try {
                    if ($attempt -eq 0 -and $Url.Host -eq 'huggingface.co' -and $env:HF_TOKEN) {
                        $request.Headers.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $env:HF_TOKEN)
                    }
                    $request.Headers.AcceptEncoding.ParseAdd('identity')
                    try { $response = $Client.Send($request, [Net.Http.HttpCompletionOption]::ResponseHeadersRead) }
                    catch { throw 'Download access failed.' }
                    if ([int]$response.StatusCode -eq 200) { return $response }
                    try {
                        if ([int]$response.StatusCode -notin @(301, 302, 303, 307, 308) -or
                            $null -eq $response.Headers.Location) { throw 'Download access failed.' }
                        $Url = [Uri]::new($Url, $response.Headers.Location)
                    }
                    finally { $response.Dispose() }
                }
                finally { $request.Dispose() }
            }
            throw 'Too many redirects.'
        }

        $base = Assert-LocalDirectory $Root
        $state = if ($IsWindows) { Join-Path $env:LOCALAPPDATA 'DevMop' } else { Join-Path $HOME '.local/state/devmop' }
        $state = Assert-LocalDirectory $state $true
        $lockPath = Join-Path $state 'operation.lock'
        if ((Test-Path -LiteralPath $lockPath) -and
            ([IO.File]::GetAttributes($lockPath) -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe operation lock.' }
        $lock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None')
        $handler = [Net.Http.HttpClientHandler]::new()
        $handler.AllowAutoRedirect = $false
        $handler.UseCookies = $false
        $client = [Net.Http.HttpClient]::new($handler)
        $client.Timeout = [TimeSpan]::FromSeconds(30)
        try {
            foreach ($item in $manifest.artifacts) {
                $destination = Join-Path $base $item.relativeDestination
                $directory = Assert-LocalDirectory ([IO.Path]::GetDirectoryName($destination)) $true
                if (Test-Path -LiteralPath $destination) { throw 'Restore destination already exists.' }
                $partial = Join-Path $directory ('.devmop-' + [Guid]::NewGuid().ToString('N') + '.partial')
                $remotePath = ($item.remoteFileName.Split('/') | ForEach-Object { [Uri]::EscapeDataString($_) }) -join '/'
                $url = [Uri]::new($item.repository.TrimEnd('/') + '/resolve/' + $item.immutableRevision + '/' + $remotePath)
                $target = [IO.File]::Open($partial, 'CreateNew', 'Write', 'None')
                try {
                    $received = Get-Download $url $client
                    try {
                        $stream = $received.Content.ReadAsStream()
                        $digest = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
                        try {
                            $bytes = [byte[]]::new(131072)
                            $remaining = [long]$item.sizeBytes
                            while ($remaining -gt 0) {
                                $count = $stream.Read($bytes, 0, [int][Math]::Min($remaining, $bytes.Length))
                                if ($count -eq 0) { throw 'Downloaded size does not match.' }
                                $digest.AppendData($bytes, 0, $count)
                                $target.Write($bytes, 0, $count)
                                $remaining -= $count
                            }
                            if ($stream.ReadByte() -ne -1 -or
                                [Convert]::ToHexString($digest.GetHashAndReset()) -ne $item.sha256) {
                                throw 'Downloaded content does not match.'
                            }
                            $target.Flush($true)
                        }
                        finally { $digest.Dispose(); $stream.Dispose() }
                    }
                    finally { $received.Dispose() }
                    $target.Dispose()
                    Assert-LocalDirectory $directory | Out-Null
                    [IO.File]::Move($partial, $destination, $false)
                }
                finally {
                    $target.Dispose()
                }
            }
        }
        finally { $client.Dispose(); $lock.Dispose() }
        """;
}
