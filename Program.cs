using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Media.Control;
using Windows.Storage.Streams;
using System.Reflection;

class Program
{
    private static GlobalSystemMediaTransportControlsSession? currentSession = null;
    private static GlobalSystemMediaTransportControlsSessionManager? manager = null;
    private static string prevTitle = "";
    private static string prevArtist = "";
    private static double lastPosition = 0;
    private static long lastUpdateTime = 0;
    private static bool lastIsPlaying = false;
    private static double duration = 0;
    private static double currentProgress = 0;
    private static bool isPlaying = false;

    private static string outputDir = Path.Combine("C:", "obs-widget");
    private static string outputFile = Path.Combine(outputDir, "obs-data.js");
    private static string alternativeCoverFileName = "alternative-cover.jpg";
    private static double seekThresholdSeconds = 3.0;
    private static double pauseDetectSeconds = 2.0;

    private static int nothingPlayingCount = 0;
    private const int NothingPlayingThreshold = 3;

    private static int updateInProgress = 0;

    static async Task UpdateFromSessionAsync()
    {
        try
        {
            var session = currentSession;
            if (session == null)
            {

                StopTimer();
                prevTitle = "";
                prevArtist = "";
                lastPosition = 0;
                lastUpdateTime = 0;
                lastIsPlaying = false;
                await File.WriteAllTextAsync(outputFile, Empty());
                return;
            }

            var media = await session.TryGetMediaPropertiesAsync();
            var timeline = session.GetTimelineProperties();
            var playback = session.GetPlaybackInfo();

            await AppendLogAsync($"{DateTimeOffset.UtcNow} - update invoked. session={(session==null?"null":"ok")}, title='{media.Title}', artist='{media.Artist}', playback={playback.PlaybackStatus}, timelinePos={timeline.Position}, timelineEnd={timeline.EndTime}");

            string title = Escape(media.Title);
            string artist = Escape(media.Artist);

            bool hasTitle = !string.IsNullOrEmpty(media.Title);
            bool reportedPlaying = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            bool timelineEmpty = timeline.EndTime == TimeSpan.Zero && timeline.Position == TimeSpan.Zero;
            bool nothingPlaying = false;

            if (!hasTitle && !reportedPlaying)
            {
                nothingPlaying = true;
            }
            else if (!reportedPlaying && timelineEmpty && !hasTitle)
            {
                nothingPlaying = true;
            }

            if (nothingPlaying)
            {
                if (!string.IsNullOrEmpty(prevTitle))
                {
                    nothingPlayingCount++;
                    try { await AppendLogAsync($"{DateTimeOffset.UtcNow} - nothingPlaying detected (count={nothingPlayingCount}). prevTitle='{prevTitle}', title='{media.Title}', playback={playback.PlaybackStatus}"); } catch { }

                    if (nothingPlayingCount < NothingPlayingThreshold)
                    {
                        return;
                    }

                    nothingPlayingCount = 0;
                }
                else
                {
                    try { await AppendLogAsync($"{DateTimeOffset.UtcNow} - nothingPlaying (no prevTitle), clearing state"); } catch { }
                }

                StopTimer();
                prevTitle = "";
                prevArtist = "";
                lastPosition = 0;
                lastUpdateTime = 0;
                lastIsPlaying = false;
                await File.WriteAllTextAsync(outputFile, Empty());
                return;
            }
            else
            {
                nothingPlayingCount = 0;
            }

            if (System.Threading.Interlocked.Exchange(ref updateInProgress, 1) == 1)
            {
                return;
            }

            double reportedPosition = timeline.Position.TotalSeconds;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            duration = timeline.EndTime.TotalSeconds;
            bool newIsPlaying = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            bool isNewTrack = title != prevTitle || artist != prevArtist;
            bool isSeek = false;
            if (!isNewTrack && lastUpdateTime != 0)
            {
                double expected = lastPosition;
                if (lastIsPlaying)
                {
                    expected = lastPosition + (now - lastUpdateTime) / 1000.0;
                }
                double diff = Math.Abs(reportedPosition - expected);
                if (diff > seekThresholdSeconds)
                {
                    isSeek = true;
                }
            }
            bool adjustedIsPlaying = newIsPlaying;
            try
            {
                if (!isSeek && lastUpdateTime != 0)
                {
                    double deltaPos = reportedPosition - lastPosition;
                    double elapsedSecs = (now - lastUpdateTime) / 1000.0;
                    if (newIsPlaying && Math.Abs(deltaPos) < 0.5 && elapsedSecs >= pauseDetectSeconds)
                    {
                        adjustedIsPlaying = false;
                        await AppendLogAsync(DateTimeOffset.UtcNow + " - autodetect: treated as pause (no progress)");
                    }
                    else if (!newIsPlaying && deltaPos > 0.5)
                    {
                        adjustedIsPlaying = true;
                        await AppendLogAsync(DateTimeOffset.UtcNow + " - autodetect: treated as playing (progress observed)");
                    }
                }
            }
            catch { }

            currentProgress = reportedPosition;
            isPlaying = adjustedIsPlaying;
            lastPosition = reportedPosition;
            lastUpdateTime = now;
            lastIsPlaying = isPlaying;
            string cover = "";
            try
            {
                string logPath = Path.Combine(outputDir, "obs-debug.log");
                if (media.Thumbnail != null)
                {
                    try
                    {
                        var stream = await media.Thumbnail.OpenReadAsync();
                        using var input = stream.AsStreamForRead();
                        string tmpName = "cover.tmp";
                        string tmpPath = Path.Combine(outputDir, tmpName);
                        string canonical = Path.Combine(outputDir, "cover.jpg");
                        try
                        {
                            using (var file = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.Read))
                            {
                                await input.CopyToAsync(file);
                            }

                            bool replaced = false;
                            int attempts = 5;
                            for (int i = 0; i < attempts; i++)
                            {
                                try
                                {
                                    if (File.Exists(canonical)) File.Delete(canonical);
                                    File.Move(tmpPath, canonical);
                                    replaced = true;
                                    break;
                                }
                                catch (IOException)
                                {
                                    await Task.Delay(100);
                                }
                                catch (Exception exMove)
                                {
                                    try { await AppendLogAsync(DateTimeOffset.UtcNow + " - cover move failed: " + exMove.Message); } catch { }
                                    break;
                                }
                            }

                            if (replaced)
                            {
                                cover = "cover.jpg?cache=" + Guid.NewGuid().ToString("N");
                                await AppendLogAsync(DateTimeOffset.UtcNow + " - cover saved (canonical updated)");
                            }
                            else
                            {
                                string altPath = Path.Combine(outputDir, alternativeCoverFileName);
                                if (File.Exists(altPath))
                                {
                                    cover = alternativeCoverFileName + "?cache=" + Guid.NewGuid().ToString("N");
                                    await AppendLogAsync(DateTimeOffset.UtcNow + " - cover: used alternative because replace failed");
                                }
                                else
                                {
                                    try
                                    {
                                        if (File.Exists(canonical)) File.Delete(canonical);
                                        File.Move(tmpPath, canonical);
                                        cover = "cover.jpg?cache=" + Guid.NewGuid().ToString("N");
                                    }
                                    catch
                                    {
                                        cover = tmpName + "?cache=" + Guid.NewGuid().ToString("N");
                                    }
                                    await AppendLogAsync(DateTimeOffset.UtcNow + " - cover saved (fallback to tmp)");
                                }
                            }
                        }
                        finally
                        {

                            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                        }

                        try
                        {
                            var dir = new DirectoryInfo(outputDir);
                            var files = dir.GetFiles("cover-*.jpg");
                            foreach (var f in files)
                            {
                                if (DateTime.UtcNow - f.CreationTimeUtc > TimeSpan.FromMinutes(5))
                                {
                                    try { f.Delete(); } catch { }
                                }
                            }
                        }
                        catch { }
                    }
                    catch (Exception exCover)
                    {
                        await AppendLogAsync(DateTimeOffset.UtcNow + " - cover save error: " + exCover.Message);
                    }
                }
                else
                {
                    try
                    {
                        string altPath = Path.Combine(outputDir, alternativeCoverFileName);
                        string canonical = Path.Combine(outputDir, "cover.jpg");
                        if (File.Exists(altPath))
                        {
                            bool copied = false;
                            int attempts = 3;
                            for (int i = 0; i < attempts; i++)
                            {
                                try
                                {
                                    if (File.Exists(canonical)) File.Delete(canonical);
                                    File.Copy(altPath, canonical);
                                    copied = true;
                                    break;
                                }
                                catch (IOException) { await Task.Delay(100); }
                                catch (Exception exCopy) { await AppendLogAsync(DateTimeOffset.UtcNow + " - alternative copy failed: " + exCopy.Message); break; }
                            }

                            if (copied)
                            {
                                cover = "cover.jpg?cache=" + Guid.NewGuid().ToString("N");
                                await AppendLogAsync(DateTimeOffset.UtcNow + " - no thumbnail: copied alternative to cover.jpg");
                            }
                            else
                            {
                                cover = alternativeCoverFileName + "?cache=" + Guid.NewGuid().ToString("N");
                                await AppendLogAsync(DateTimeOffset.UtcNow + " - no thumbnail: using alternative but could not copy to canonical");
                            }
                        }
                        else
                        {
                            await AppendLogAsync(DateTimeOffset.UtcNow + " - no thumbnail provided by session for '" + title + "' by '" + artist + "' and alternative not found");
                        }
                    }
                    catch (Exception exAlt)
                    {
                        try { await AppendLogAsync(DateTimeOffset.UtcNow + " - error checking alternative cover: " + exAlt.Message); } catch { }
                    }
                }
            }
            catch (Exception exLog)
            {
                try { await AppendLogAsync(DateTimeOffset.UtcNow + " - logging error: " + exLog.Message); } catch { }
            }

            await WriteJs(currentProgress, duration, isPlaying, title, artist, cover, isSeek);

            if (isPlaying) StartTimer(); else StopTimer();

            prevTitle = title;
            prevArtist = artist;
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(outputFile, "// update error: " + Escape(ex.Message));
        }
        finally
        {
            try { System.Threading.Interlocked.Exchange(ref updateInProgress, 0); } catch { }
        }
    }

    private static string Empty() => "window.obsData = {};";
    private static string Escape(string? s) => s == null ? "" : s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    private static void StartTimer() { /* implement timer if needed */ }
    private static void StopTimer() { /* implement timer if needed */ }

    private static async Task AppendLogAsync(string text)
    {
        try
        {
            Directory.CreateDirectory(outputDir);
            string p = Path.Combine(outputDir, "obs-debug.log");
            await File.AppendAllTextAsync(p, text + "\n");
        }
        catch (Exception ex)
        {
            try { Console.WriteLine("Log error: " + ex.Message); } catch { }
        }
    }

    private static async Task WriteJs(double progress, double duration, bool playing, string title, string artist, string cover, bool isSeek)
    {
        var obj = new
        {
            progress,
            duration,
            isPlaying = playing,
            title,
            artist,
            cover,
            isSeek,
            updatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        string json = JsonSerializer.Serialize(obj);
        string js = "window.obsData = " + json + ";";

        try
        {
            Directory.CreateDirectory(outputDir);
            string tmp = Path.Combine(outputDir, "obs-data.tmp.js");
            await File.WriteAllTextAsync(tmp, js);
            try { File.Move(tmp, outputFile, true); } catch { File.Copy(tmp, outputFile, true); try { File.Delete(tmp); } catch { } }
        }
        catch (Exception ex)
        {
            await AppendLogAsync(DateTimeOffset.UtcNow + " - write js error: " + ex.Message);
        }
    }

    private static void ExtractEmbeddedResources()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var names = asm.GetManifestResourceNames();
            foreach (var res in names)
            {

                if (!res.StartsWith("obs.")) continue;
                var relative = res.Substring("obs.".Length);
                var outPath = Path.Combine(outputDir, relative);
                var dir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using var rs = asm.GetManifestResourceStream(res);
                if (rs == null) continue;
                using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write);
                rs.CopyTo(fs);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("ExtractEmbeddedResources error: " + ex.Message);
            throw;
        }
    }

    static async Task Main()
    {
        Console.WriteLine("VkObsBridge started");

        Console.CancelKeyPress += (sender, e) =>
        {
            e.Cancel = true; 
            Console.WriteLine("Ctrl+C перехвачен — приложение продолжит работу. Для принудительного завершения используйте Диспетчер задач.");
        };
        try
        {
            ExtractEmbeddedResources();
            Console.WriteLine($"Static files extracted to: {outputDir}");
        }
        catch (Exception ex)
        {
            Console.WriteLine("Resource extraction error: " + ex.Message);
        }

        string marker = Path.Combine(outputDir, ".installed");
        Console.WriteLine("Чтобы включить виджет в OBS:\n1) Создайте источник типа 'Browser'.\n2) Вставьте URL или путь: file:///C:/obs-widget/obs-widget.html\n3) Назовите источник: 'obs widget' (по желанию).\n4) (Опционально) Добавьте ссылку на поток/источник, если нужно: <вставьте URL или rtmp-адрес сюда>\n");
        if (!File.Exists(marker))
        {
            try
            {
                Directory.CreateDirectory(outputDir);
                File.WriteAllText(marker, DateTimeOffset.UtcNow.ToString("o"));
            }
            catch { }
        }
        await InitializeAsync();
        await Task.Delay(Timeout.InfiniteTimeSpan);
    }

    private static async Task InitializeAsync()
    {
        try
        {
            Directory.CreateDirectory(outputDir);
            try
            {
                var dir = new DirectoryInfo(outputDir);
                foreach (var f in dir.GetFiles("cover-*.jpg"))
                {
                    try { f.Delete(); } catch { }
                }
                foreach (var f in dir.GetFiles("cover-*.tmp"))
                {
                    try { f.Delete(); } catch { }
                }
            }
            catch { }

            manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            currentSession = manager.GetCurrentSession();
            AttachSessionHandlers(currentSession);
            manager.CurrentSessionChanged += async (s, e) =>
            {
                try
                {
                    var newSession = manager?.GetCurrentSession();
                    AttachSessionHandlers(newSession);
                    currentSession = newSession;
                    await UpdateFromSessionAsync();
                }
                catch { }
            };
            await UpdateFromSessionAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine("InitializeAsync error: " + ex.Message);
        }
    }

    private static void AttachSessionHandlers(GlobalSystemMediaTransportControlsSession? session)
    {
        try
        {
            if (currentSession != null)
            {
                currentSession.MediaPropertiesChanged -= CurrentSession_MediaPropertiesChanged;
                currentSession.PlaybackInfoChanged -= CurrentSession_PlaybackInfoChanged;
                currentSession.TimelinePropertiesChanged -= CurrentSession_TimelinePropertiesChanged;
            }
        }
        catch { }

        if (session == null) return;

        session.MediaPropertiesChanged += CurrentSession_MediaPropertiesChanged;
        session.PlaybackInfoChanged += CurrentSession_PlaybackInfoChanged;
        session.TimelinePropertiesChanged += CurrentSession_TimelinePropertiesChanged;
    }

    private static async void CurrentSession_MediaPropertiesChanged(GlobalSystemMediaTransportControlsSession? sender, object args)
    {
        await UpdateFromSessionAsync();
    }

    private static async void CurrentSession_PlaybackInfoChanged(GlobalSystemMediaTransportControlsSession? sender, object args)
    {
        await UpdateFromSessionAsync();
    }

    private static async void CurrentSession_TimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession? sender, object args)
    {
        await UpdateFromSessionAsync();
    }
}
