using System.Diagnostics;

string root = AppContext.BaseDirectory;
using var report = File.CreateText(Path.Combine(root, "format-results.txt"));
report.AutoFlush = true;
report.WriteLine($"OS {Environment.OSVersion.Version}");
string player = Path.Combine(root, "player", "FFmpeg.PlayerDemo.exe");
string sample = Path.Combine(root, "player", "self-test.mp4");
string encoder = Path.Combine(root, "fixture-encoder", "ffmpeg.exe");
string resultFile = Path.Combine(root, "player", "probe-result.txt");
int failures = 0;

Check("MP4 H.264/AAC", sample, video: true, audio: true);
CheckLocalLinks();
Check("UNC path rejected", @"\\localhost\no-media-test-share\clip.mp4", false, false, "UnsupportedLocalMediaPathException");
Check("Device namespace rejected", @"\\.\NUL", false, false, "UnsupportedLocalMediaPathException");
Check("Alternate data stream rejected", sample + ":other", false, false, "UnsupportedLocalMediaPathException");
string offline = Path.Combine(Directory.CreateTempSubdirectory("ffmpeg-offline-").FullName, "offline.mp4");
File.Copy(sample, offline);
File.SetAttributes(offline, FileAttributes.Offline);
Check("Offline file rejected", offline, false, false, "UnsupportedLocalMediaPathException");
Reject("Local concat reference disguised as media", "playlist.blob", "ffconcat version 1.0\nfile 'player/self-test.mp4'\n", "External media references");
Reject("HLS with external URL", "playlist.m3u8", "#EXTM3U\n#EXT-X-TARGETDURATION:2\n#EXTINF:2,\nhttp://127.0.0.1:9/segment.ts\n#EXT-X-ENDLIST\n", "External media references");
Check("Explicit URL rejected", "https://127.0.0.1:9/clip.mp4", false, false, "local media");
if (args is ["--local-paths"])
{
    report.WriteLine($"RESULT failures={failures}");
    return failures == 0 ? 0 : 1;
}

Fixture("WebM VP9 10-bit/Opus", "vp9-opus.webm", true, true,
    "-i", "testsrc2=size=160x96:rate=24", "-f", "lavfi", "-i", "sine=sample_rate=48000",
    "-c:v", "libvpx-vp9", "-pix_fmt", "yuv420p10le", "-c:a", "libopus");
Fixture("AVI MPEG-4 Part 2", "mpeg4.avi", true, false,
    "-i", "testsrc2=size=160x96:rate=24", "-c:v", "mpeg4", "-an");
Fixture("FLAC mono 24-bit 44.1 kHz", "mono.flac", false, true,
    "-i", "sine=sample_rate=44100", "-c:a", "flac", "-sample_fmt", "s32");
Fixture("MP3 mono 22.05 kHz", "mono.mp3", false, true,
    "-i", "sine=sample_rate=22050", "-c:a", "libmp3lame");
Fixture("MPEG-TS MPEG-2/MP2 with unrecognized extension", "transport.blob", true, true,
    "-i", "testsrc2=size=160x96:rate=24", "-f", "lavfi", "-i", "sine=sample_rate=32000",
    "-c:v", "mpeg2video", "-c:a", "mp2", "-f", "mpegts");
Fixture("PNG RGB24 still", "still.png", true, false,
    "-i", "testsrc=size=160x96:rate=1", "-frames:v", "1", "-update", "1");

Reject("Malformed MP4", "broken.mp4", "invalid media data", "InvalidDataException");
Reject("Subtitle-only input", "subtitle.srt", "1\r\n00:00:00,000 --> 00:00:01,000\r\nnot media\r\n", "No decodable audio or video");
report.WriteLine($"RESULT failures={failures}");
return failures == 0 ? 0 : 1;

void CheckLocalLinks()
{
    string directory = Directory.CreateTempSubdirectory("ffmpeg-links-").FullName;
    string target = Path.GetDirectoryName(sample)!;
    try
    {
        string link = Path.Combine(directory, "local-link.mp4");
        File.CreateSymbolicLink(link, sample);
        Check("File symlink to local MP4", link, true, true);

        string relative = Path.Combine(directory, "relative.mp4");
        File.CreateSymbolicLink(relative, Path.GetFileName(link));
        Check("Relative symlink chain to local MP4", relative, true, true);

        string loop = Path.Combine(directory, "loop.mp4");
        File.CreateSymbolicLink(loop, Path.GetFileName(loop));
        Check("Symlink cycle rejected", loop, false, false, "UnsupportedLocalMediaPathException");

        string remote = Path.Combine(directory, "remote.mp4");
        File.CreateSymbolicLink(remote, @"\\localhost\no-media-test-share\clip.mp4");
        Check("Symlink to UNC rejected", remote, false, false, "UnsupportedLocalMediaPathException");

        string localDirectory = Path.Combine(directory, "local-directory");
        Directory.CreateSymbolicLink(localDirectory, target);
        Check("Directory symlink to local MP4", Path.Combine(localDirectory, Path.GetFileName(sample)), true, true);

        string remoteDirectory = Path.Combine(directory, "remote-directory");
        Directory.CreateSymbolicLink(remoteDirectory, @"\\localhost\no-media-test-share");
        Check("Directory symlink to UNC rejected", Path.Combine(remoteDirectory, "clip.mp4"), false, false,
            "UnsupportedLocalMediaPathException");
    }
    catch (IOException error) when ((error.HResult & 0xFFFF) == 1314)
    {
        report.WriteLine("SKIP File symlink: Windows did not grant symlink creation privilege.");
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
    {
        failures++;
        report.WriteLine($"FAIL File symlink setup: {error.GetType().Name} ({error.HResult:X8})");
    }

    try
    {
        string junction = Path.Combine(directory, "junction");
        WindowsJunction.Create(junction, target);
        Check("Directory junction to local MP4", Path.Combine(junction, Path.GetFileName(sample)), true, true);
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
    {
        failures++;
        report.WriteLine($"FAIL Junction setup: {error.Message}");
    }
}

void Reject(string name, string file, string contents, string expected)
{
    string path = Path.Combine(root, file);
    File.WriteAllText(path, contents);
    Check(name, path, false, false, expected);
}

void Fixture(string name, string file, bool video, bool audio, params string[] arguments)
{
    string output = Path.Combine(root, file);
    try
    {
        int exit = Run(encoder, ["-hide_banner", "-nostdin", "-y", "-f", "lavfi", .. arguments, "-t", "2", output]);
        if (exit != 0 || !File.Exists(output)) throw new InvalidOperationException($"fixture encoder exit={exit}");
        Check(name, output, video, audio);
    }
    catch (Exception error) when (error is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
    {
        failures++;
        report.WriteLine($"FAIL {name}: {error.Message}");
    }
}

void Check(string name, string path, bool video, bool audio, string? expectedFailure = null)
{
    try
    {
        File.Delete(resultFile);
        int exit = Run(player, ["--probe", path]);
        string result = File.Exists(resultFile) ? File.ReadAllText(resultFile).ReplaceLineEndings(" | ") : "no probe report";
        bool passed = expectedFailure == null
            ? exit == 0 && result.StartsWith("PASS ", StringComparison.Ordinal) &&
                result.Contains($"video={video} audio={audio}", StringComparison.Ordinal)
            : exit == 1 && result.StartsWith("FAIL ", StringComparison.Ordinal) &&
                result.Contains(expectedFailure, StringComparison.OrdinalIgnoreCase);
        report.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}: exit={exit}; {result}");
        if (!passed) failures++;
    }
    catch (Exception error) when (error is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
    {
        failures++;
        report.WriteLine($"FAIL {name}: {error.Message}");
    }
}

int Run(string executable, string[] arguments)
{
    var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = root };
    foreach (string argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not launch test executable.");
    if (process.WaitForExit(20_000)) return process.ExitCode;
    process.Kill(entireProcessTree: true);
    throw new TimeoutException($"{Path.GetFileName(executable)} did not exit.");
}
