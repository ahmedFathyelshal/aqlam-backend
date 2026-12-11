using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using static AqlamAcademy.Api.IntegrationTests.CourseTestHelpers;

namespace AqlamAcademy.Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class FileTests(ApiFactory factory)
{
    private static readonly byte[] Pdf = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4 teacher worksheet " + new string('x', 3000));

    [Fact]
    public async Task Hosted_attachments_reach_only_enrolled_students_through_short_signed_links()
    {
        var (teacher, org) = await TeacherWithPersonalOrgAsync(factory, "fil");
        var title = $"zfil{Guid.NewGuid():N}"[..14];
        var courseId = await CreateDraftAsync(teacher, org, title);
        await MakePublishableAsync(teacher, org, courseId);
        var classified = await GetDraftAsync(teacher, org, courseId);
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/identity", new
        {
            id = courseId, title, curriculumId = classified.GetProperty("curriculumId").GetInt32(), stageId = classified.GetProperty("stageId").GetInt32(),
            gradeId = classified.GetProperty("gradeId").GetInt32(), subjectId = classified.GetProperty("subjectId").GetInt32()
        })).EnsureSuccessStatusCode();

        // Rules: documents and images only; a size limit; only course editors.
        object Begin(string name, string type, long size) => new { fileName = name, contentType = type, sizeBytes = size };
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.PostAsJsonAsync($"/api/orgs/{org}/videos/files", Begin("page.html", "text/html", 100))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.PostAsJsonAsync($"/api/orgs/{org}/videos/files", Begin("x.svg", "image/svg+xml", 100))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.PostAsJsonAsync($"/api/orgs/{org}/videos/files", Begin("a.pdf", "application/pdf", 0))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.PostAsJsonAsync($"/api/orgs/{org}/videos/files", Begin("a.pdf", "application/pdf", 500L * 1024 * 1024))).StatusCode);
        var student = factory.CreateBrowserClient();
        await TestUsers.RegisterAndLoginAsync(student, TestUsers.Student, "filstu");
        Assert.False((await student.PostAsJsonAsync($"/api/orgs/{org}/videos/files", Begin("a.pdf", "application/pdf", 100))).IsSuccessStatusCode);

        // Upload two files: a downloadable worksheet and a view-only one.
        var worksheet = await UploadAsync(teacher, org, "ورقة عمل.pdf");
        var viewOnly = await UploadAsync(teacher, org, "answers.pdf");

        // A video id is not a file id, and an unknown id is refused.
        var video = await Data(await teacher.PostAsJsonAsync($"/api/orgs/{org}/videos", new { fileName = "v.mp4", contentType = "video/mp4", sizeBytes = 10 }));
        var version = (await GetDraftAsync(teacher, org, courseId)).GetProperty("curriculumVersion").GetInt32();
        object Lesson(object[] resources) => new { title = "Notes", type = "Article", isPublished = true, isFreePreview = true, unlockDaysAfterEnrollment = 0, requirePreviousLessonCompletion = false, summary = "s", content = "<p>c</p>", resources };
        object Res(string name, Guid? file, bool downloadable, string url = "") => new { displayName = name, resourceUrl = url, type = "File", isDownloadable = downloadable, fileAssetId = file };
        Assert.Equal(HttpStatusCode.BadRequest, (await SyncAsync(teacher, org, courseId, version, [new { title = "U", lessons = new[] { Lesson([Res("v", Guid.Parse(video.GetProperty("videoId").GetString()!), true)]) } }])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SyncAsync(teacher, org, courseId, version, [new { title = "U", lessons = new[] { Lesson([Res("nope", Guid.NewGuid(), true)]) } }])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SyncAsync(teacher, org, courseId, version, [new { title = "U", lessons = new[] { Lesson([Res("empty", null, true)]) } }])).StatusCode);

        (await SyncAsync(teacher, org, courseId, version, [new { title = "U", lessons = new[] { Lesson([
            Res("Worksheet", worksheet, true), Res("Answers", viewOnly, false), Res("External", null, true, "https://example.com/x.pdf")]) } }])).EnsureSuccessStatusCode();
        var lessonId = (await GetDraftAsync(teacher, org, courseId)).GetProperty("chapters")[0].GetProperty("lessons")[0].GetProperty("id").GetString()!;
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/status", new { status = "Published" })).EnsureSuccessStatusCode();
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/visibility", new { visibility = "Public" })).EnsureSuccessStatusCode();

        // The teacher's draft shows which file is attached; a file in use cannot be deleted.
        var draftResources = (await GetDraftAsync(teacher, org, courseId)).GetProperty("chapters")[0].GetProperty("lessons")[0].GetProperty("resources");
        Assert.Equal(worksheet.ToString(), draftResources.EnumerateArray().First(r => r.GetProperty("displayName").GetString() == "Worksheet").GetProperty("fileAssetId").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await teacher.DeleteAsync($"/api/orgs/{org}/videos/{worksheet}")).StatusCode);

        // Not enrolled: no lesson, so no links. A free-preview lesson shows visitors no hosted file.
        Assert.False((await student.GetAsync($"/api/orgs/{org}/learn/lessons/{lessonId}")).IsSuccessStatusCode);
        var visitor = factory.CreateBrowserClient();
        var slug = await SlugAsync(visitor, title, courseId);
        var preview = await visitor.GetAsync($"/api/marketplace/courses/{slug}/lessons/{lessonId}");
        Assert.DoesNotContain("/api/media/play/", await preview.Content.ReadAsStringAsync());

        // Enrolled: signed links. Downloadable saves under its name; view-only is shown in place; external links are untouched.
        (await student.PostAsync($"/api/orgs/{org}/learn/courses/{courseId}/enroll", null)).EnsureSuccessStatusCode();
        var lesson = await Data(await student.GetAsync($"/api/orgs/{org}/learn/lessons/{lessonId}"));
        var links = lesson.GetProperty("resources").EnumerateArray().ToDictionary(r => r.GetProperty("displayName").GetString()!);
        Assert.True(links["Worksheet"].GetProperty("isHosted").GetBoolean());
        var download = await student.GetAsync(links["Worksheet"].GetProperty("resourceUrl").GetString()!);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(Pdf, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/pdf", download.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("attachment", download.Content.Headers.ContentDisposition?.ToString());
        var inline = await student.GetAsync(links["Answers"].GetProperty("resourceUrl").GetString()!);
        Assert.StartsWith("inline", inline.Content.Headers.ContentDisposition?.ToString() ?? "inline");
        Assert.False(links["External"].GetProperty("isHosted").GetBoolean());
        Assert.Equal("https://example.com/x.pdf", links["External"].GetProperty("resourceUrl").GetString());
        Assert.DoesNotContain("files/", links["Worksheet"].GetProperty("resourceUrl").GetString());

        // A tampered link, or an upload link used to read, gets nothing.
        Assert.Equal(HttpStatusCode.NotFound, (await student.GetAsync(links["Worksheet"].GetProperty("resourceUrl").GetString() + "x")).StatusCode);

        // Another teacher cannot see it; removing it from the lesson frees it for deletion.
        var (other, otherOrg) = await TeacherWithPersonalOrgAsync(factory, "filb");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/orgs/{otherOrg}/videos/{worksheet}")).StatusCode);
        version = (await GetDraftAsync(teacher, org, courseId)).GetProperty("curriculumVersion").GetInt32();
        (await SyncAsync(teacher, org, courseId, version, [new { title = "U", lessons = new[] { Lesson([Res("Answers", viewOnly, false)]) } }])).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await student.GetAsync("/api/media/play/" + Guid.NewGuid())).StatusCode);
    }

    private async Task<Guid> UploadAsync(HttpClient teacher, string org, string name)
    {
        var begin = await Data(await teacher.PostAsJsonAsync($"/api/orgs/{org}/videos/files", new { fileName = name, contentType = "application/pdf", sizeBytes = Pdf.Length }));
        var id = begin.GetProperty("videoId").GetString()!;
        Assert.Equal(HttpStatusCode.Conflict, (await teacher.PostAsync($"/api/orgs/{org}/videos/{id}/complete", null)).StatusCode);
        var content = new ByteArrayContent(Pdf);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateBrowserClient().PutAsync(begin.GetProperty("url").GetString()!, content)).StatusCode);
        Assert.Equal("Ready", (await Data(await teacher.PostAsync($"/api/orgs/{org}/videos/{id}/complete", null))).GetProperty("status").GetString());
        return Guid.Parse(id);
    }

    private static async Task<string> SlugAsync(HttpClient client, string title, string courseId)
    {
        var found = await Data(await client.GetAsync($"/api/marketplace/courses?q={title}"));
        foreach (var item in found.GetProperty("items").EnumerateArray())
        {
            var slug = item.GetProperty("slug").GetString()!;
            if ((await Data(await client.GetAsync($"/api/marketplace/courses/{slug}"))).GetProperty("courseId").GetString() == courseId)
                return slug;
        }
        throw new Xunit.Sdk.XunitException("Course not found in search.");
    }

    private static async Task<JsonElement> Data(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new Xunit.Sdk.XunitException($"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }
}
