using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static AqlamAcademy.Api.IntegrationTests.CourseTestHelpers;

namespace AqlamAcademy.Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class AiTutorTests(ApiFactory factory)
{
    [Fact]
    public async Task The_tutor_answers_only_from_the_teachers_lessons_and_respects_the_switch_the_limit_and_enrolment()
    {
        var (teacher, org) = await TeacherWithPersonalOrgAsync(factory, "aitutor");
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
                    content = "<p>Resistance equals voltage divided by current. The formula is R = V / I and it is measured in ohms.</p><p>A longer wire has more resistance.</p>"
                }
            }
        }])).EnsureSuccessStatusCode();
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/status", new { status = "Published" })).EnsureSuccessStatusCode();
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/visibility", new { visibility = "Public" })).EnsureSuccessStatusCode();

        var student = factory.CreateBrowserClient();
        await TestUsers.RegisterAndLoginAsync(student, TestUsers.Student, "aistu");
        (await student.PostAsync($"/api/orgs/{org}/learn/courses/{courseId}/enroll", null)).EnsureSuccessStatusCode();
        var ask = $"/api/orgs/{org}/learn/courses/{courseId}/ai/ask";
        object Q(string text) => new { question = text };

        // Off by default: hidden and refused.
        Assert.False((await Data(await student.GetAsync($"/api/orgs/{org}/learn/courses/{courseId}/ai"))).GetProperty("available").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await student.PostAsJsonAsync(ask, Q("What is the formula for resistance?"))).StatusCode);

        // Only course editors can change the settings; the rules on limits and lengths hold.
        Assert.False((await student.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/ai-settings", new { isEnabled = true, dailyQueryLimit = 5 })).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/ai-settings", new { isEnabled = true, dailyQueryLimit = 501 })).StatusCode);
        var saved = await Data(await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/ai-settings",
            new { isEnabled = true, dailyQueryLimit = 3, welcomeMessage = "<b>Hello</b> there" }));
        Assert.True(saved.GetProperty("ready").GetBoolean());
        Assert.Equal("Hello there", saved.GetProperty("welcomeMessage").GetString());

        var status = await Data(await student.GetAsync($"/api/orgs/{org}/learn/courses/{courseId}/ai"));
        Assert.True(status.GetProperty("available").GetBoolean());
        Assert.Equal(3, status.GetProperty("remainingToday").GetInt32());

        // Too short or too long.
        Assert.Equal(HttpStatusCode.BadRequest, (await student.PostAsJsonAsync(ask, Q("hi"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await student.PostAsJsonAsync(ask, Q(new string('x', 501)))).StatusCode);

        // Covered by the lesson: answered with the lesson as source.
        var answer = await Data(await student.PostAsJsonAsync(ask, Q("What is the formula for resistance?")));
        Assert.False(answer.GetProperty("refused").GetBoolean());
        Assert.Contains("R = V / I", answer.GetProperty("answer").GetString());
        // The title and summary help matching but are not part of the answer text.
        Assert.DoesNotContain("Voltage, current and resistance.", answer.GetProperty("answer").GetString());
        Assert.Equal("Ohm's law", answer.GetProperty("sources")[0].GetProperty("lessonTitle").GetString());
        Assert.Equal(2, answer.GetProperty("remainingToday").GetInt32());

        // Not covered: refused, nothing invented.
        var outside = await Data(await student.PostAsJsonAsync(ask, Q("Who won the world cup in history?")));
        Assert.True(outside.GetProperty("refused").GetBoolean());
        Assert.Equal(string.Empty, outside.GetProperty("answer").GetString());

        // Feedback, then the daily limit.
        (await student.PostAsJsonAsync($"/api/orgs/{org}/learn/courses/{courseId}/ai/{answer.GetProperty("queryId").GetString()}/rating", new { helpful = true })).EnsureSuccessStatusCode();
        (await student.PostAsJsonAsync(ask, Q("Does a longer wire change resistance?"))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.TooManyRequests, (await student.PostAsJsonAsync(ask, Q("What is the formula for resistance?"))).StatusCode);

        // Someone who is not enrolled cannot use it.
        var outsider = factory.CreateBrowserClient();
        await TestUsers.RegisterAndLoginAsync(outsider, TestUsers.Student, "aiout");
        Assert.False((await outsider.PostAsJsonAsync(ask, Q("What is the formula for resistance?"))).IsSuccessStatusCode);

        // Switched off again: closed at once.
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/ai-settings", new { isEnabled = false, dailyQueryLimit = 3 })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await student.PostAsJsonAsync(ask, Q("What is the formula for resistance?"))).StatusCode);
    }

    [Fact]
    public async Task A_long_lesson_cannot_be_pulled_out_through_the_tutor()
    {
        var (teacher, org) = await TeacherWithPersonalOrgAsync(factory, "aicap");
        var courseId = await CreateDraftAsync(teacher, org);
        await MakePublishableAsync(teacher, org, courseId);
        var version = (await GetDraftAsync(teacher, org, courseId)).GetProperty("curriculumVersion").GetInt32();
        var sentences = string.Concat(Enumerable.Range(1, 60).Select(i => $"Photosynthesis step {i} converts light energy into chemical energy inside the chloroplast. "));
        (await SyncAsync(teacher, org, courseId, version, [new
        {
            title = "Unit 1",
            lessons = new object[]
            {
                new { title = "Photosynthesis", type = "Article", isPublished = true, isFreePreview = false, unlockDaysAfterEnrollment = 0, requirePreviousLessonCompletion = false,
                      summary = "How plants make food.", content = "<p>" + sentences + "</p>" }
            }
        }])).EnsureSuccessStatusCode();
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/status", new { status = "Published" })).EnsureSuccessStatusCode();
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/visibility", new { visibility = "Public" })).EnsureSuccessStatusCode();
        // A teacher may ask for 500 questions a day; the platform ceiling still applies.
        (await teacher.PutAsJsonAsync($"/api/orgs/{org}/courses/{courseId}/ai-settings", new { isEnabled = true, dailyQueryLimit = 500 })).EnsureSuccessStatusCode();

        var student = factory.CreateBrowserClient();
        await TestUsers.RegisterAndLoginAsync(student, TestUsers.Student, "aicapst");
        (await student.PostAsync($"/api/orgs/{org}/learn/courses/{courseId}/enroll", null)).EnsureSuccessStatusCode();

        Assert.Equal(30, (await Data(await student.GetAsync($"/api/orgs/{org}/learn/courses/{courseId}/ai"))).GetProperty("remainingToday").GetInt32() + 0);
        var answer = await Data(await student.PostAsJsonAsync($"/api/orgs/{org}/learn/courses/{courseId}/ai/ask", new { question = "How does photosynthesis convert light energy?" }));
        Assert.False(answer.GetProperty("refused").GetBoolean());
        Assert.InRange(answer.GetProperty("answer").GetString()!.Length, 50, 501);
        Assert.InRange(answer.GetProperty("sources")[0].GetProperty("excerpt").GetString()!.Length, 1, 101);
        Assert.Equal(29, answer.GetProperty("remainingToday").GetInt32());
    }

    private static async Task<JsonElement> Data(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }
}
