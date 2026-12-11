using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static AqlamAcademy.Api.IntegrationTests.CourseTestHelpers;

namespace AqlamAcademy.Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class ChatTests(ApiFactory factory)
{
    private static readonly int ThisYear = DateTime.UtcNow.Year;

    [Fact]
    public async Task Students_and_parents_write_to_staff_only_and_unread_counts_follow_the_conversation()
    {
        var (teacher, org) = await TeacherWithPersonalOrgAsync(factory, "chat");
        var orgId = await OrgIdAsync(teacher, org);
        var teacherId = await IdAsync(teacher);
        var courseId = await MarketplaceTests.PublicCourseAsync(teacher, org, $"Chat {Guid.NewGuid():N}"[..14]);

        var student = await JoinedStudentAsync(org, courseId, "chs");
        var other = await JoinedStudentAsync(org, courseId, "cho");
        var studentId = await IdAsync(student);
        var otherId = await IdAsync(other);
        var stranger = factory.CreateBrowserClient();
        await TestUsers.RegisterAndLoginAsync(stranger, TestUsers.Student, "chx");

        // Students never write to students, and outsiders to nobody.
        Assert.Equal(HttpStatusCode.Forbidden, (await student.PostAsJsonAsync("/api/chat/conversations", new { organizationId = orgId, userId = otherId })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PostAsJsonAsync("/api/chat/conversations", new { organizationId = orgId, userId = teacherId })).StatusCode);
        Assert.Equal(0, (await Data(await stranger.GetAsync($"/api/chat/contacts?organizationId={orgId}"))).GetArrayLength());

        // A student sees only staff to write to; the teacher sees the students.
        Assert.Equal([teacherId], (await Data(await student.GetAsync($"/api/chat/contacts?organizationId={orgId}"))).EnumerateArray().Select(c => c.GetProperty("userId").GetString()).ToArray());
        Assert.Contains((await Data(await teacher.GetAsync($"/api/chat/contacts?organizationId={orgId}"))).EnumerateArray(), c => c.GetProperty("userId").GetString() == studentId);

        // Start (twice gives the same conversation), send, and the teacher sees it as unread.
        var conversation = await Data(await student.PostAsJsonAsync("/api/chat/conversations", new { organizationId = orgId, userId = teacherId }));
        var id = conversation.GetProperty("id").GetString();
        Assert.Equal(id, (await Data(await student.PostAsJsonAsync("/api/chat/conversations", new { organizationId = orgId, userId = teacherId }))).GetProperty("id").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await student.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "   " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await student.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = new string('x', 2001) })).StatusCode);
        (await student.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "Hello teacher" })).EnsureSuccessStatusCode();
        (await student.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "Another question" })).EnsureSuccessStatusCode();

        Assert.Equal(2, (await Data(await teacher.GetAsync("/api/chat/unread-count"))).GetInt32());
        Assert.Equal(0, (await Data(await student.GetAsync("/api/chat/unread-count"))).GetInt32());
        var inbox = await Data(await teacher.GetAsync("/api/chat/conversations"));
        var item = Assert.Single(inbox.GetProperty("items").EnumerateArray());
        Assert.Equal("Student", item.GetProperty("otherRole").GetString());
        Assert.Equal(2, item.GetProperty("unreadCount").GetInt32());

        // A bell notification was raised once, not once per message.
        var notes = (await Data(await teacher.GetAsync("/api/me/notifications"))).GetProperty("items").EnumerateArray()
            .Where(n => n.GetProperty("type").GetString() == "Message").ToList();
        Assert.Single(notes);

        // Opening the thread marks it read; the teacher answers and the student sees one unread.
        var thread = await Data(await teacher.GetAsync($"/api/chat/conversations/{id}"));
        Assert.Equal(2, thread.GetProperty("messages").GetArrayLength());
        Assert.Equal(0, (await Data(await teacher.GetAsync("/api/chat/unread-count"))).GetInt32());
        (await teacher.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "Hi, ask away" })).EnsureSuccessStatusCode();
        Assert.Equal(1, (await Data(await student.GetAsync("/api/chat/unread-count"))).GetInt32());

        // Nobody else can read or write in it.
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/chat/conversations/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "hi" })).StatusCode);
    }

    [Fact]
    public async Task A_parent_may_write_only_while_linked_to_a_child_of_the_school_and_reports_reach_the_moderators()
    {
        var (teacher, org) = await TeacherWithPersonalOrgAsync(factory, "chp");
        var orgId = await OrgIdAsync(teacher, org);
        var teacherId = await IdAsync(teacher);
        var courseId = await MarketplaceTests.PublicCourseAsync(teacher, org, $"Chat {Guid.NewGuid():N}"[..14]);

        var parent = factory.CreateBrowserClient();
        await TestUsers.RegisterAndLoginAsync(parent, TestUsers.Parent, "chpar");
        // Not linked yet: a parent has no standing with this teacher.
        Assert.Equal(HttpStatusCode.Forbidden, (await parent.PostAsJsonAsync("/api/chat/conversations", new { organizationId = orgId, userId = teacherId })).StatusCode);

        // The parent creates a child account and enrols them in the teacher's course.
        var child = await Data(await parent.PostAsJsonAsync("/api/me/children/new",
            new { userName = $"kid{Guid.NewGuid():N}"[..16], password = TestUsers.Password, fullName = "Lina", birthYear = ThisYear - 9, acceptTerms = true }));
        var childId = child.GetProperty("userId").GetString();
        (await parent.PostAsync($"/api/orgs/{org}/learn/courses/{courseId}/enroll?forUserId={childId}", null)).EnsureSuccessStatusCode();

        // The parent is now the parent of a child of the school, and can write to its staff.
        Assert.Contains((await Data(await parent.GetAsync("/api/chat/organizations"))).EnumerateArray(), o => o.GetProperty("id").GetString() == orgId);
        Assert.Contains((await Data(await parent.GetAsync($"/api/chat/contacts?organizationId={orgId}"))).EnumerateArray(), c => c.GetProperty("userId").GetString() == teacherId);
        var id = (await Data(await parent.PostAsJsonAsync("/api/chat/conversations", new { organizationId = orgId, userId = teacherId }))).GetProperty("id").GetString();
        var sent = await Data(await parent.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "Is Lina keeping up?" }));
        var messageId = sent.GetProperty("id").GetString();

        // The teacher reports it (reason needed); a second report by the same person is refused; the sender can't report their own.
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.PostAsJsonAsync($"/api/chat/messages/{messageId}/report", new { reason = "" })).StatusCode);
        (await teacher.PostAsJsonAsync($"/api/chat/messages/{messageId}/report", new { reason = "Rude" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await teacher.PostAsJsonAsync($"/api/chat/messages/{messageId}/report", new { reason = "Rude" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await parent.PostAsJsonAsync($"/api/chat/messages/{messageId}/report", new { reason = "Rude" })).StatusCode);

        // Only the platform admin sees the queue; hiding replaces the text for both sides.
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.GetAsync("/api/platform/chat/reports")).StatusCode);
        var admin = factory.CreateBrowserClient();
        (await admin.PostAsJsonAsync("/api/Auth/login", new { userName = ApiFactory.PlatformAdminUserName, password = ApiFactory.PlatformAdminPassword })).EnsureSuccessStatusCode();
        var report = (await Data(await admin.GetAsync("/api/platform/chat/reports"))).EnumerateArray().First(r => r.GetProperty("messageId").GetString() == messageId);
        Assert.Contains(report.GetProperty("context").EnumerateArray(), l => l.GetProperty("isReported").GetBoolean() && l.GetProperty("body").GetString() == "Is Lina keeping up?");
        var reportId = report.GetProperty("id").GetString();
        (await admin.PostAsJsonAsync($"/api/platform/chat/reports/{reportId}/resolve", new { hideMessage = true })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/platform/chat/reports/{reportId}/resolve", new { hideMessage = false })).StatusCode);
        var message = (await Data(await parent.GetAsync($"/api/chat/conversations/{id}"))).GetProperty("messages").EnumerateArray().Single(m => m.GetProperty("id").GetString() == messageId);
        Assert.True(message.GetProperty("isHidden").GetBoolean());
        Assert.Equal(JsonValueKind.Null, message.GetProperty("body").ValueKind);
    }

    [Fact]
    public async Task Sending_too_fast_is_slowed_down()
    {
        var (teacher, org) = await TeacherWithPersonalOrgAsync(factory, "chf");
        var orgId = await OrgIdAsync(teacher, org);
        var courseId = await MarketplaceTests.PublicCourseAsync(teacher, org, $"Chat {Guid.NewGuid():N}"[..14]);
        var student = await JoinedStudentAsync(org, courseId, "chfs");
        var id = (await Data(await student.PostAsJsonAsync("/api/chat/conversations", new { organizationId = orgId, userId = await IdAsync(teacher) }))).GetProperty("id").GetString();

        for (var i = 0; i < 20; i++)
            (await student.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = $"m{i}" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.TooManyRequests, (await student.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "one more" })).StatusCode);
    }

    private async Task<HttpClient> JoinedStudentAsync(string org, string courseId, string prefix)
    {
        var student = factory.CreateBrowserClient();
        await TestUsers.RegisterAndLoginAsync(student, TestUsers.Student, prefix);
        (await student.PostAsync($"/api/orgs/{org}/learn/courses/{courseId}/enroll", null)).EnsureSuccessStatusCode();
        return student;
    }

    private static async Task<string> OrgIdAsync(HttpClient client, string slug) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/me/memberships")).GetProperty("data").EnumerateArray()
            .First(m => m.GetProperty("slug").GetString() == slug).GetProperty("organizationId").GetString()!;

    private static async Task<string> IdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/Auth/me")).GetProperty("data").GetProperty("id").GetString()!;

    private static async Task<JsonElement> Data(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new Xunit.Sdk.XunitException($"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }
}
