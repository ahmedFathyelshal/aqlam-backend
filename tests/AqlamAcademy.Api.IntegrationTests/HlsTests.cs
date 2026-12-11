using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using static AqlamAcademy.Api.IntegrationTests.CourseTestHelpers;

namespace AqlamAcademy.Api.IntegrationTests;

/// <summary>
/// Encrypted streaming. Needs ffmpeg: set AQLAM_TEST_FFMPEG to its path (or have it on PATH). Without it the test ends
/// at once, so a machine with no ffmpeg stays green but proves nothing: CI must provide it.
/// </summary>
[Collection(ApiCollection.Name)]
public class HlsTests(ApiFactory factory)
{
    private static string? Ffmpeg()
    {
        var path = Environment.GetEnvironmentVariable("AQLAM_TEST_FFMPEG") is { Length: > 0 } p ? p : "ffmpeg";
        try
        {
            using var probe = Process.Start(new ProcessStartInfo(path, "-version") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
            probe!.WaitForExit(10000);
            return probe.ExitCode == 0 ? path : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    [Fact]
    public async Task A_video_is_prepared_as_an_encrypted_stream_that_only_a_fresh_token_can_open()
    {
        if (Ffmpeg() is not { } ffmpeg)
            return;

        var mp4 = Path.Combine(Path.GetTempPath(), $"aqlam-test-{Guid.NewGuid():N}.mp4");
        using (var make = Process.Start(new ProcessStartInfo(ffmpeg,
                   $"-y -nostdin -loglevel error -f lavfi -i testsrc=duration=14:size=320x240:rate=15 -f lavfi -i sine=frequency=440:duration=14 -c:v libx264 -pix_fmt yuv420p -c:a aac -shortest \"{mp4}\"")
               { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!)
        {
            await make.WaitForExitAsync();
            Assert.Equal(0, make.ExitCode);
        }
        var bytes = await File.ReadAllBytesAsync(mp4);
        File.Delete(mp4);

        var (teacher, org) = await TeacherWithPersonalOrgAsync(factory, "hls");
        var courseId = await CreateDraftAsync(teacher, org, "Streaming");
        await MakePublishableAsync(teacher, org, courseId);

        var begin = await Data(await teacher.PostAsJsonAsync($"/api/orgs/{org}/videos", new { fileName = "lesson.mp4", contentType = "video/mp4", sizeBytes = bytes.Length }));
        var videoId = begin.GetProperty("videoId").GetString()!;
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateBrowserClient().PutAsync(begin.GetProperty("url").GetString()!, content)).StatusCode);
        (await teacher.PostAsync($"/api/orgs/{org}/videos/{videoId}/complete", null)).EnsureSuccessStatusCode();

        var version = (await GetDraftAsync(teacher, org, courseId)).GetProperty("curriculumVersion").GetInt32();
        (await SyncAsync(teacher, org, courseId, version, [new { title = "U", lessons = new[] { new
        {
            title = "Hosted", type = "Video", videoAssetId = Guid.Parse(videoId), isFreePreview = false, isPublished = true, unlockDaysAfterEnrollment = 0, requirePreviousLessonCompletion = false
        } } }])).EnsureSuccessStatusCode();
        var lessonId = (await GetDraftAsync(teacher, org, courseId)).GetProperty("chapters")[0].GetProperty("lessons")[0].GetProperty("id").GetString()!;
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/status", new { status = "Published" })).EnsureSuccessStatusCode();
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/visibility", new { visibility = "Public" })).EnsureSuccessStatusCode();

        // The worker prepares it in the background.
        string status = "";
        for (var i = 0; i < 120 && status != "Ready" && status != "Failed"; i++)
        {
            await Task.Delay(1000);
            status = (await Data(await teacher.GetAsync($"/api/orgs/{org}/videos/{videoId}"))).GetProperty("streamStatus").GetString()!;
        }
        Assert.Equal("Ready", status);

        var student = factory.CreateBrowserClient();
        await TestUsers.RegisterAndLoginAsync(student, TestUsers.Student, "hlsstu");
        Assert.False((await student.GetAsync($"/api/orgs/{org}/learn/lessons/{lessonId}")).IsSuccessStatusCode);
        (await student.PostAsync($"/api/orgs/{org}/learn/courses/{courseId}/enroll", null)).EnsureSuccessStatusCode();

        // The student gets a stream address, never the uploaded file.
        var lesson = await Data(await student.GetAsync($"/api/orgs/{org}/learn/lessons/{lessonId}"));
        Assert.True(lesson.GetProperty("streaming").GetBoolean());
        var streamUrl = lesson.GetProperty("videoUrl").GetString()!;
        Assert.StartsWith("/api/media/hls/", streamUrl);
        Assert.DoesNotContain("/videos/", streamUrl);

        var playlist = await (await student.GetAsync(streamUrl)).Content.ReadAsStringAsync();
        Assert.Contains("#EXT-X-KEY:METHOD=AES-128,URI=\"/api/media/hls/", playlist);
        Assert.DoesNotContain("KEYURI", playlist);
        var lines = playlist.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var keyUrl = lines.First(l => l.StartsWith("#EXT-X-KEY")).Split('"')[1];
        var segments = lines.Where(l => !l.StartsWith('#')).ToList();
        Assert.True(segments.Count >= 2, "a 14-second video must be cut into several segments");
        Assert.All(segments, s => Assert.StartsWith("/api/media/play/", s));

        // The segments are encrypted; the key opens them.
        var segment = await student.GetByteArrayAsync(segments[0]);
        Assert.NotEqual(0x47, segment[0]);
        var key = await student.GetByteArrayAsync(keyUrl);
        Assert.Equal(16, key.Length);
        var iv = new byte[16];
        using var aes = Aes.Create();
        aes.Key = key;
        var plain = aes.DecryptCbc(segment, iv, PaddingMode.PKCS7);
        Assert.Equal(0x47, plain[0]); // MPEG-TS sync byte

        // The key is handed out only a few times per token.
        HttpStatusCode last = HttpStatusCode.OK;
        for (var i = 0; i < 12 && last == HttpStatusCode.OK; i++)
            last = (await student.GetAsync(keyUrl)).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);

        // Tampered or missing tokens open nothing.
        Assert.Equal(HttpStatusCode.NotFound, (await student.GetAsync(streamUrl.Replace("/hls/", "/hls/x"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await student.GetAsync(keyUrl + "x")).StatusCode);
    }

    private static async Task<JsonElement> Data(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new Xunit.Sdk.XunitException($"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }
}
