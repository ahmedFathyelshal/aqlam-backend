using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AqlamAcademy.Infrastructure.Persistence;
using AqlamAcademy.Infrastructure.Persistence.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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

        // The course outline tells the student who teaches it, and the school list carries the slug the "Message the teacher" links use.
        Assert.Equal(teacherId, (await Data(await student.GetAsync($"/api/orgs/{org}/learn/courses/{courseId}"))).GetProperty("teacherUserId").GetString());
        Assert.Contains((await Data(await student.GetAsync("/api/chat/organizations"))).EnumerateArray(), o => o.GetProperty("slug").GetString() == org);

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

    [Fact]
    public async Task Staff_get_a_draft_reply_from_their_own_lessons_only_when_the_helper_is_on_and_the_lessons_cover_it()
    {
        var (teacher, org) = await TeacherWithPersonalOrgAsync(factory, "chai");
        var orgId = await OrgIdAsync(teacher, org);
        var teacherId = await IdAsync(teacher);
        var courseId = await CreateDraftAsync(teacher, org);
        await MakePublishableAsync(teacher, org, courseId);
        var version = (await GetDraftAsync(teacher, org, courseId)).GetProperty("curriculumVersion").GetInt32();
        (await SyncAsync(teacher, org, courseId, version, [new
        {
            title = "Unit 1",
            lessons = new object[]
            {
                new
                {
                    title = "Ohm's law", type = "Article", isPublished = true, isFreePreview = false, unlockDaysAfterEnrollment = 0, requirePreviousLessonCompletion = false,
                    summary = "Voltage, current and resistance.",
                    content = "<p>Resistance equals voltage divided by current. The formula is R = V / I and it is measured in ohms.</p>"
                }
            }
        }])).EnsureSuccessStatusCode();
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/status", new { status = "Published" })).EnsureSuccessStatusCode();
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/visibility", new { visibility = "Public" })).EnsureSuccessStatusCode();
        var student = await JoinedStudentAsync(org, courseId, "chais");

        var id = (await Data(await student.PostAsJsonAsync("/api/chat/conversations", new { organizationId = orgId, userId = teacherId }))).GetProperty("id").GetString();
        var suggest = $"/api/orgs/{org}/chat/conversations/{id}/suggest-reply";

        // Nothing to answer yet; students can't ask for drafts.
        Assert.Equal("NoQuestion", (await Data(await teacher.PostAsync(suggest, null))).GetProperty("status").GetString());
        Assert.False((await student.PostAsync(suggest, null)).IsSuccessStatusCode);

        (await student.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "What is the formula for resistance?" })).EnsureSuccessStatusCode();
        // Helper off for the course: the lessons are not read.
        Assert.Equal("NoCourses", (await Data(await teacher.PostAsync(suggest, null))).GetProperty("status").GetString());

        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/ai-settings", new { isEnabled = true, dailyQueryLimit = 5 })).EnsureSuccessStatusCode();
        var draft = await Data(await teacher.PostAsync(suggest, null));
        Assert.Equal("Ready", draft.GetProperty("status").GetString());
        Assert.Contains("R = V / I", draft.GetProperty("text").GetString());
        Assert.Equal("Ohm's law", draft.GetProperty("sources")[0].GetString());
        // Nothing was sent by itself.
        Assert.Single((await Data(await student.GetAsync($"/api/chat/conversations/{id}"))).GetProperty("messages").EnumerateArray());

        // A question the lessons do not cover gets no draft.
        (await student.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "Who won the world cup in history?" })).EnsureSuccessStatusCode();
        var none = await Data(await teacher.PostAsync(suggest, null));
        Assert.Equal("NotCovered", none.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, none.GetProperty("text").ValueKind);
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

    [Fact]
    public async Task An_unread_message_is_emailed_once_and_the_school_can_switch_chat_off()
    {
        var (teacher, org) = await TeacherWithPersonalOrgAsync(factory, "chatm");
        var orgId = await OrgIdAsync(teacher, org);
        var teacherId = await IdAsync(teacher);
        var courseId = await MarketplaceTests.PublicCourseAsync(teacher, org, $"Mail {Guid.NewGuid():N}"[..14]);
        var student = await JoinedStudentAsync(org, courseId, "chm");
        var conversation = await Data(await student.PostAsJsonAsync("/api/chat/conversations", new { organizationId = orgId, userId = teacherId }));
        var id = conversation.GetProperty("id").GetString();
        (await student.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "Are you there?" })).EnsureSuccessStatusCode();

        // Not yet: the reader still has time to see it in the app.
        Assert.Null(await Mail(TimeSpan.Zero));
        var first = await Mail(TimeSpan.FromMinutes(20));
        Assert.NotNull(first);
        // The same unread run is never announced twice, also after a second message.
        (await student.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "Hello?" })).EnsureSuccessStatusCode();
        Assert.Equal(first, await Mail(TimeSpan.FromMinutes(40)));
        // Once read, a new message starts a new run.
        // The first run was simulated in the future; put that email in the past, where a real one would be.
        using (var scope = factory.Services.CreateScope())
        {
            var past = DateTime.UtcNow.AddHours(-1);
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ChatConversations.Where(x => x.Id == Guid.Parse(id!))
                .ExecuteUpdateAsync(x => x.SetProperty(c => c.LowEmailedAtUtc, c => c.LowEmailedAtUtc == null ? null : past)
                    .SetProperty(c => c.HighEmailedAtUtc, c => c.HighEmailedAtUtc == null ? null : past));
            first = past;
        }
        (await teacher.GetAsync($"/api/chat/conversations/{id}")).EnsureSuccessStatusCode();
        (await student.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "One more" })).EnsureSuccessStatusCode();
        Assert.True(await Mail(TimeSpan.FromMinutes(20)) > first);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Organizations.Where(o => o.Id == Guid.Parse(orgId)).ExecuteUpdateAsync(o => o.SetProperty(x => x.ChatEnabled, false));
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await student.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "Still there?" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.PostAsJsonAsync("/api/chat/conversations", new { organizationId = orgId, userId = teacherId })).StatusCode);
        Assert.Equal(0, (await Data(await student.GetAsync($"/api/chat/contacts?organizationId={orgId}"))).GetArrayLength());
        // What was already written stays readable.
        Assert.False((await Data(await student.GetAsync($"/api/chat/conversations/{id}"))).GetProperty("conversation").GetProperty("chatOpen").GetBoolean());

        // Runs the mailer as of a later moment and returns when the teacher was last emailed about this conversation.
        async Task<DateTime?> Mail(TimeSpan later)
        {
            using var scope = factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<UnreadChatMailer>().SendDueAsync(DateTime.UtcNow + later, CancellationToken.None);
            var row = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ChatConversations.AsNoTracking()
                .SingleAsync(x => x.Id == Guid.Parse(id!));
            return row.UserLowId == Guid.Parse(teacherId) ? row.LowEmailedAtUtc : row.HighEmailedAtUtc;
        }
    }

    [Fact]
    public async Task A_new_message_is_pushed_to_the_browsers_the_receiver_signed_up_and_dead_ones_are_dropped()
    {
        var (teacher, org) = await TeacherWithPersonalOrgAsync(factory, "chatp");
        var orgId = await OrgIdAsync(teacher, org);
        var teacherId = await IdAsync(teacher);
        var courseId = await MarketplaceTests.PublicCourseAsync(teacher, org, $"Push {Guid.NewGuid():N}"[..14]);
        var student = await JoinedStudentAsync(org, courseId, "chp");

        // The browser asks which key to use; a subscription must be a real https address.
        Assert.False(string.IsNullOrEmpty((await Data(await teacher.GetAsync("/api/me/push/key"))).GetProperty("publicKey").GetString()));
        var good = $"https://push.example/{Guid.NewGuid():N}";
        var dead = $"https://push.example/gone-{Guid.NewGuid():N}";
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.PostAsJsonAsync("/api/me/push/subscriptions", new { endpoint = "http://insecure.example/x", p256dh = "k", auth = "a" })).StatusCode);
        (await teacher.PostAsJsonAsync("/api/me/push/subscriptions", new { endpoint = good, p256dh = "BPublicKeyValue", auth = "authsecret" })).EnsureSuccessStatusCode();
        (await teacher.PostAsJsonAsync("/api/me/push/subscriptions", new { endpoint = dead, p256dh = "BPublicKeyValue", auth = "authsecret" })).EnsureSuccessStatusCode();
        // Signing the same browser up twice keeps one row.
        (await teacher.PostAsJsonAsync("/api/me/push/subscriptions", new { endpoint = good, p256dh = "BPublicKeyValue", auth = "authsecret" })).EnsureSuccessStatusCode();

        var conversation = await Data(await student.PostAsJsonAsync("/api/chat/conversations", new { organizationId = orgId, userId = teacherId }));
        (await student.PostAsJsonAsync($"/api/chat/conversations/{conversation.GetProperty("id").GetString()}/messages", new { body = "Hello teacher" })).EnsureSuccessStatusCode();

        for (var i = 0; i < 50 && !factory.Pushes.Sent.ContainsKey(good); i++)
            await Task.Delay(100);
        Assert.True(factory.Pushes.Sent.TryGetValue(good, out var payloads), "the teacher's browser was not pushed");
        var payload = JsonDocument.Parse(payloads.First()).RootElement;
        Assert.Contains("/chat/", payload.GetProperty("link").GetString());

        // The browser that reported itself gone is removed; the live one stays.
        using var scope = factory.Services.CreateScope();
        var platform = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        for (var i = 0; i < 50 && await platform.PushSubscriptions.AnyAsync(s => s.Endpoint == dead); i++)
            await Task.Delay(100);
        Assert.False(await platform.PushSubscriptions.AnyAsync(s => s.Endpoint == dead));
        Assert.Equal(1, await platform.PushSubscriptions.CountAsync(s => s.Endpoint == good));

        // Turning it off removes the subscription.
        (await teacher.PostAsJsonAsync("/api/me/push/unsubscribe", new { endpoint = good })).EnsureSuccessStatusCode();
        Assert.False(await platform.PushSubscriptions.AnyAsync(s => s.Endpoint == good));
    }

    [Fact]
    public async Task The_teacher_of_a_course_is_the_one_assigned_in_its_class_for_students_and_parents_alike()
    {
        var school = await TestSchool.CreateAsync(factory);
        var orgId = await OrgIdAsync(school.Owner, school.Slug);
        var classId = await school.CreateClassAsync("Teach-A");
        var assigned = await school.AddMemberAsync("Teacher", prefix: "ta");
        var student = await school.AddMemberAsync("Student", prefix: "ts");

        // A course made by the school's administrator and a class assignment for another teacher.
        var assignment = await TestSchool.DataAsync(await school.Owner.PostAsJsonAsync($"{school.Api}/classes/{classId}/assignments", new { subjectName = "Maths", teacherUserId = assigned.UserId }));
        var taughtCourse = assignment.GetProperty("courseId").GetString()!;
        var plainCourse = await CreateDraftAsync(school.Owner, school.Slug, "Library");
        foreach (var course in new[] { taughtCourse, plainCourse })
        {
            await MakePublishableAsync(school.Owner, school.Slug, course);
            (await school.Owner.PutAsJsonAsync($"{school.Api}/courses/{course}/status", new { status = "Published" })).EnsureSuccessStatusCode();
        }

        var kid = await school.AddMemberAsync("Student", prefix: "tk");
        var childId = kid.UserId;
        var parent = (await FamilyTestHelpers.ParentAsync(factory, "tpar")).Client;
        var invite = await Data(await school.Owner.PostAsync($"{school.Api}/members/{childId}/parent-invites", null));
        (await parent.PostAsJsonAsync("/api/me/children", new { code = invite.GetProperty("code").GetString() })).EnsureSuccessStatusCode();
        foreach (var course in new[] { taughtCourse, plainCourse })
            (await school.Owner.PostAsJsonAsync($"{school.Api}/courses/{course}/enrollments", new { userNames = new[] { kid.UserName, student.UserName } })).EnsureSuccessStatusCode();

        async Task<string?> StudentSees(string course) =>
            (await Data(await student.Client.GetAsync($"{school.Api}/learn/courses/{course}"))).GetProperty("teacherUserId").GetString();
        async Task<Dictionary<string, string?>> ParentSees() =>
            (await Data(await parent.GetAsync($"{school.Api}/children/{childId}"))).GetProperty("courses").EnumerateArray()
                .ToDictionary(c => c.GetProperty("courseId").GetString()!, c => c.TryGetProperty("teacherUserId", out var t) ? t.GetString() : null);

        // The assigned teacher shows; a course nobody teaches (made by the administrator) shows no one.
        Assert.Equal(assigned.UserId, await StudentSees(taughtCourse));
        Assert.Null(await StudentSees(plainCourse));
        var seen = await ParentSees();
        Assert.Equal(assigned.UserId, seen[taughtCourse]);
        Assert.Null(seen[plainCourse]);

        // Switching chat off removes the teacher from both pages, so the buttons disappear.
        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Organizations
                .Where(o => o.Id == Guid.Parse(orgId)).ExecuteUpdateAsync(o => o.SetProperty(x => x.ChatEnabled, false));
        Assert.Null(await StudentSees(taughtCourse));
        Assert.Null((await ParentSees())[taughtCourse]);
    }

    [Fact]
    public async Task A_person_can_mute_one_kind_of_push_and_still_get_the_others()
    {
        var (teacher, org) = await TeacherWithPersonalOrgAsync(factory, "chatq");
        var orgId = await OrgIdAsync(teacher, org);
        var teacherId = await IdAsync(teacher);
        var courseId = await MarketplaceTests.PublicCourseAsync(teacher, org, $"Mute {Guid.NewGuid():N}"[..14]);
        var student = await JoinedStudentAsync(org, courseId, "chq");
        var endpoint = $"https://push.example/{Guid.NewGuid():N}";
        (await teacher.PostAsJsonAsync("/api/me/push/subscriptions", new { endpoint, p256dh = "BPublicKeyValue", auth = "authsecret" })).EnsureSuccessStatusCode();

        // Everything is on to begin with; an unknown type is refused.
        var before = await Data(await teacher.GetAsync("/api/me/push/preferences"));
        Assert.All(before.GetProperty("types").EnumerateArray(), t => Assert.True(t.GetProperty("enabled").GetBoolean()));
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.PutAsJsonAsync("/api/me/push/preferences", new { muted = new[] { "Nonsense" } })).StatusCode);

        // Messages muted: a new message raises the bell notification but sends no push.
        var saved = await Data(await teacher.PutAsJsonAsync("/api/me/push/preferences", new { muted = new[] { "Message" } }));
        Assert.False(saved.GetProperty("types").EnumerateArray().Single(t => t.GetProperty("type").GetString() == "Message").GetProperty("enabled").GetBoolean());
        Assert.True(saved.GetProperty("types").EnumerateArray().Single(t => t.GetProperty("type").GetString() == "Announcement").GetProperty("enabled").GetBoolean());

        var conversation = await Data(await student.PostAsJsonAsync("/api/chat/conversations", new { organizationId = orgId, userId = teacherId }));
        var id = conversation.GetProperty("id").GetString();
        (await student.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "Hello teacher" })).EnsureSuccessStatusCode();
        Assert.Equal(1, (await Data(await teacher.GetAsync("/api/me/notifications"))).GetProperty("unreadCount").GetInt32());
        await Task.Delay(1500);
        Assert.False(factory.Pushes.Sent.ContainsKey(endpoint), "a muted kind was pushed");

        // Un-muting restores it: the next run of unread messages (after the teacher reads) is pushed.
        (await teacher.PutAsJsonAsync("/api/me/push/preferences", new { muted = Array.Empty<string>() })).EnsureSuccessStatusCode();
        (await teacher.GetAsync($"/api/chat/conversations/{id}")).EnsureSuccessStatusCode(); // opening marks it read
        (await student.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "Another one" })).EnsureSuccessStatusCode();
        for (var i = 0; i < 50 && !factory.Pushes.Sent.ContainsKey(endpoint); i++)
            await Task.Delay(100);
        Assert.True(factory.Pushes.Sent.ContainsKey(endpoint), "the un-muted kind was not pushed");
    }
}
