using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using static AqlamAcademy.Api.IntegrationTests.CourseTestHelpers;

namespace AqlamAcademy.Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class VideoTests(ApiFactory factory)
{
    private static readonly byte[] Bytes = Enumerable.Range(0, 5000).Select(i => (byte)(i % 251)).ToArray();

    [Fact]
    public async Task A_teacher_uploads_a_video_students_play_it_through_signed_links_with_a_watermark()
    {
        var (teacher, org) = await TeacherWithPersonalOrgAsync(factory, "vid");
        var title = $"zvid{Guid.NewGuid():N}"[..14];
        var courseId = await CreateDraftAsync(teacher, org, title);
        await MakePublishableAsync(teacher, org, courseId);
        var classified = await GetDraftAsync(teacher, org, courseId);
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/identity", new
        {
            id = courseId, title, curriculumId = classified.GetProperty("curriculumId").GetInt32(), stageId = classified.GetProperty("stageId").GetInt32(),
            gradeId = classified.GetProperty("gradeId").GetInt32(), subjectId = classified.GetProperty("subjectId").GetInt32()
        })).EnsureSuccessStatusCode();

        // Rules: only MP4 or WebM, a size limit, and only people who can edit courses.
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.PostAsJsonAsync($"/api/orgs/{org}/videos", new { fileName = "a.avi", contentType = "video/x-msvideo", sizeBytes = 100 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.PostAsJsonAsync($"/api/orgs/{org}/videos", new { fileName = "a.mp4", contentType = "video/mp4", sizeBytes = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.PostAsJsonAsync($"/api/orgs/{org}/videos", new { fileName = "a.mp4", contentType = "video/mp4", sizeBytes = 50L * 1024 * 1024 * 1024 })).StatusCode);
        var student = factory.CreateBrowserClient();
        await TestUsers.RegisterAndLoginAsync(student, TestUsers.Student, "vidstu");
        Assert.False((await student.PostAsJsonAsync($"/api/orgs/{org}/videos", new { fileName = "a.mp4", contentType = "video/mp4", sizeBytes = 100 })).IsSuccessStatusCode);

        // Upload: ask, send the file to the address, confirm.
        var begin = await Data(await teacher.PostAsJsonAsync($"/api/orgs/{org}/videos", new { fileName = "../../lesson 1.mp4", contentType = "video/mp4", sizeBytes = Bytes.Length }));
        var videoId = begin.GetProperty("videoId").GetString()!;
        var uploadUrl = begin.GetProperty("url").GetString()!;
        Assert.Equal(HttpStatusCode.Conflict, (await teacher.PostAsync($"/api/orgs/{org}/videos/{videoId}/complete", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Put(uploadUrl + "x", "video/mp4")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(uploadUrl, "video/webm")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Put(uploadUrl, "video/mp4")).StatusCode);
        var done = await Data(await teacher.PostAsync($"/api/orgs/{org}/videos/{videoId}/complete", null));
        Assert.Equal("Ready", done.GetProperty("status").GetString());
        Assert.Equal(Bytes.Length, done.GetProperty("sizeBytes").GetInt64());
        Assert.Equal("lesson 1.mp4", done.GetProperty("fileName").GetString());

        // A lesson can only use a finished video of this organization.
        var version = (await GetDraftAsync(teacher, org, courseId)).GetProperty("curriculumVersion").GetInt32();
        object HostedLesson(Guid asset, bool preview) => new { title = "Hosted", type = "Video", videoAssetId = asset, isFreePreview = preview, isPublished = true, unlockDaysAfterEnrollment = 0, requirePreviousLessonCompletion = false };
        Assert.Equal(HttpStatusCode.BadRequest, (await SyncAsync(teacher, org, courseId, version, [new { title = "Unit", lessons = new[] { HostedLesson(Guid.NewGuid(), false) } }])).StatusCode);
        (await SyncAsync(teacher, org, courseId, version, [new { title = "Unit", lessons = new[] { HostedLesson(Guid.Parse(videoId), true) } }])).EnsureSuccessStatusCode();
        var lessonId = (await GetDraftAsync(teacher, org, courseId)).GetProperty("chapters")[0].GetProperty("lessons")[0].GetProperty("id").GetString()!;
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/status", new { status = "Published" })).EnsureSuccessStatusCode();
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/visibility", new { visibility = "Public" })).EnsureSuccessStatusCode();

        // A video in use cannot be deleted.
        Assert.Equal(HttpStatusCode.Conflict, (await teacher.DeleteAsync($"/api/orgs/{org}/videos/{videoId}")).StatusCode);

        // The student plays it from a signed link; the viewer's name is shown over it.
        (await student.PostAsync($"/api/orgs/{org}/learn/courses/{courseId}/enroll", null)).EnsureSuccessStatusCode();
        var lesson = await Data(await student.GetAsync($"/api/orgs/{org}/learn/lessons/{lessonId}"));
        Assert.True(lesson.GetProperty("hostedVideo").GetBoolean());
        var playUrl = lesson.GetProperty("videoUrl").GetString()!;
        Assert.StartsWith("/api/media/play/", playUrl);
        Assert.Contains("vidstu", lesson.GetProperty("watermark").GetString());

        var whole = await student.GetAsync(playUrl);
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal(Bytes, await whole.Content.ReadAsByteArrayAsync());
        Assert.Equal("video/mp4", whole.Content.Headers.ContentType?.MediaType);
        var ranged = await student.SendAsync(new HttpRequestMessage(HttpMethod.Get, playUrl) { Headers = { Range = new RangeHeaderValue(10, 19) } });
        Assert.Equal(HttpStatusCode.PartialContent, ranged.StatusCode);
        Assert.Equal(Bytes[10..20], await ranged.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await student.GetAsync(playUrl + "tampered")).StatusCode);
        // An upload link is not a playback link.
        Assert.Equal(HttpStatusCode.NotFound, (await student.GetAsync(uploadUrl.Replace("/upload/", "/play/"))).StatusCode);

        // A free preview is open to visitors, also as a signed link.
        var visitor = factory.CreateBrowserClient();
        var slug = await SlugAsync(visitor, title, courseId);
        var preview = await Data(await visitor.GetAsync($"/api/marketplace/courses/{slug}/lessons/{lessonId}"));
        Assert.True(preview.GetProperty("hostedVideo").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync(preview.GetProperty("videoUrl").GetString()!)).StatusCode);

        // Another teacher cannot see or remove it.
        var (other, otherOrg) = await TeacherWithPersonalOrgAsync(factory, "vidb");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/orgs/{otherOrg}/videos/{videoId}")).StatusCode);

        // An unused video can be deleted, and its file goes with it.
        var spare = await Data(await teacher.PostAsJsonAsync($"/api/orgs/{org}/videos", new { fileName = "spare.mp4", contentType = "video/mp4", sizeBytes = Bytes.Length }));
        Assert.Equal(HttpStatusCode.OK, (await Put(spare.GetProperty("url").GetString()!, "video/mp4")).StatusCode);
        (await teacher.PostAsync($"/api/orgs/{org}/videos/{spare.GetProperty("videoId").GetString()}/complete", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await teacher.DeleteAsync($"/api/orgs/{org}/videos/{spare.GetProperty("videoId").GetString()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await teacher.GetAsync($"/api/orgs/{org}/videos/{spare.GetProperty("videoId").GetString()}")).StatusCode);
    }

    private async Task<HttpResponseMessage> Put(string url, string contentType)
    {
        var anonymous = factory.CreateBrowserClient();
        var content = new ByteArrayContent(Bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return await anonymous.PutAsync(url, content);
    }

    private static async Task<string> SlugAsync(HttpClient client, string title, string courseId)
    {
        var found = await Data(await client.GetAsync($"/api/marketplace/courses?q={title}"));
        foreach (var item in found.GetProperty("items").EnumerateArray())
        {
            var slug = item.GetProperty("slug").GetString()!;
            var page = await Data(await client.GetAsync($"/api/marketplace/courses/{slug}"));
            if (page.GetProperty("courseId").GetString() == courseId)
                return slug;
        }
        throw new Xunit.Sdk.XunitException("Course not found in the marketplace.");
    }

    private static async Task<JsonElement> Data(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new Xunit.Sdk.XunitException($"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }
}
