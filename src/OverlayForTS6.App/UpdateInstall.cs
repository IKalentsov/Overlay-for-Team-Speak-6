using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using OverlayForTS6.Core.Updates;
using OverlayForTS6.Core.Config;

namespace OverlayForTS6.App;

internal sealed class UpdateInstall(string exe, ReleaseResult release)
{
    private const string Startup = "OVERLAY_TS6_UPDATE";
    private readonly Guid _id = Guid.NewGuid();
    internal string Temporary => $"{exe}.{_id:N}.download";
    internal string Backup => $"{exe}.{_id:N}.previous";
    private bool _ownsDownload;

    public async Task DownloadAsync(HttpClient http, string current, CancellationToken token)
    {
        if (release.Tag is not { } tag || !ReleaseCheck.IsUpgrade(current, tag) ||
            release.Digest is not { Length: 71 } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal))
            throw new InvalidDataException("GitHub не подтвердил версию или контрольную сумму файла.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        try
        {
            await using (var file = new FileStream(Temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                _ownsDownload = true;
                var url = new Uri($"https://github.com/{ReleaseCheck.Repository}/releases/download/{tag}/OverlayForTS6.exe");
                using var response = await GetAsync(http, url, ct);
                await response.Content.CopyToAsync(file, ct);
                file.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            using var verified = Verify(Temporary);
        }
        catch
        {
            Discard();
            throw;
        }
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient http, Uri url, CancellationToken token)
    {
        var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode is HttpStatusCode.Found or HttpStatusCode.RedirectKeepVerb)
        {
            var location = response.Headers.Location;
            response.Dispose();
            if (location is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true } ||
                location.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException("Неизвестный источник загрузки.");
            response = await http.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, token);
        }
        if (response.StatusCode == HttpStatusCode.OK) return response;
        response.Dispose();
        throw new HttpRequestException($"GitHub вернул HTTP {(int)response.StatusCode}.");
    }

    private FileStream Verify(string path)
    {
        var file = File.OpenRead(path);
        try
        {
            var hash = Convert.ToHexString(SHA256.HashData(file));
            if (!string.Equals(release.Digest, "sha256:" + hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Контрольная сумма файла не совпала.");
            // Windows может вернуть ресурсы ещё работающего exe по исходному пути.
            if (path == Temporary && FileVersionInfo.GetVersionInfo(path).ProductVersion != release.Tag![1..])
                throw new InvalidDataException("Версия файла не совпала с тегом релиза.");
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public void Discard()
    {
        if (!_ownsDownload) return;
        try { File.Delete(Temporary); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Apply()
    {
        try { ReplaceAndStart(StartAndWait); }
        catch (Exception ex) { UpdateDialog.Show(release, ex); }
    }

    internal void ReplaceAndStart(Action start)
    {
        try
        {
            File.Replace(Temporary, exe, Backup);
            _ownsDownload = false;
            Action? restoreSettings = null;
            try
            {
                // Проверяем повторно и запрещаем запись/переименование до запуска.
                using var verified = Verify(exe);
                if (release.ResetFields is { } fields)
                    restoreSettings = ConfigLoader.ResetForUpdate(Path.Combine(Path.GetDirectoryName(exe)!, "overlay.json"), fields);
                start();
            }
            catch
            {
                // Работающий старый exe нельзя открыть на запись как источник File.Replace.
                File.Move(Backup, exe, overwrite: true);
                restoreSettings?.Invoke();
                throw;
            }
        }
        finally
        {
            Discard();
        }
    }

    private void StartAndWait()
    {
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\OverlayForTS6.{_id:N}");
        var info = new ProcessStartInfo(exe) { UseShellExecute = false };
        info.Environment[Startup] = $"{Environment.ProcessId}:{_id:N}";
        using var child = Process.Start(info) ?? throw new IOException("Не удалось запустить новую версию.");
        var deadline = Environment.TickCount64 + 30000;
        while (!ready.WaitOne(100))
        {
            if (child.HasExited) throw new IOException("Новая версия завершилась при запуске.");
            if (Environment.TickCount64 >= deadline)
                throw new IOException("Новая версия не подтвердила запуск. Закройте её перед повторной попыткой.");
        }
    }

    public static void ConfirmStartup()
    {
        var data = Environment.GetEnvironmentVariable(Startup)?.Split(':');
        if (data is not [var parent, var key] || !int.TryParse(parent, out int pid) ||
            !Guid.TryParseExact(key, "N", out var id)) return;
        Environment.SetEnvironmentVariable(Startup, null);
        if (!EventWaitHandle.TryOpenExisting($@"Local\OverlayForTS6.{id:N}", out var ready)) return;
        using (ready)
        {
            var backup = $"{Environment.ProcessPath}.{id:N}.previous";
            ready.Set();
            _ = Task.Run(async () =>
            {
                try
                {
                    using var old = Process.GetProcessById(pid);
                    await old.WaitForExitAsync();
                }
                catch (ArgumentException) { } // Уже завершился.
                try { File.Delete(backup); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            });
        }
    }
}
