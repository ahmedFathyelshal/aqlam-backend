using AqlamAcademy.Domain.Organizations;
using Microsoft.EntityFrameworkCore;

namespace AqlamAcademy.Infrastructure.Persistence.Services;

/// <summary>
/// Who to write to about a course: the teacher assigned to it in a class; otherwise its creator, only if that person
/// teaches here (in a school the creator is often the administrator). Courses with neither have no entry.
/// </summary>
public static class CourseTeachers
{
    public static async Task<Dictionary<Guid, (Guid UserId, string Name)>> ForAsync(TenantDbContext tenant, ApplicationDbContext platform,
        Guid organizationId, IReadOnlyCollection<Guid> courseIds, CancellationToken cancellationToken)
    {
        if (!await platform.Organizations.AnyAsync(o => o.Id == organizationId && o.ChatEnabled, cancellationToken))
            return [];
        var assigned = await tenant.TeachingAssignments.AsNoTracking().Where(a => courseIds.Contains(a.CourseId))
            .OrderBy(a => a.SubjectName).Select(a => new { a.CourseId, a.TeacherUserId }).ToListAsync(cancellationToken);
        var authors = await tenant.Courses.AsNoTracking().Where(c => courseIds.Contains(c.Id))
            .Select(c => new { c.Id, c.CreatedByUserId }).ToListAsync(cancellationToken);
        var userIds = assigned.Select(a => a.TeacherUserId).Concat(authors.Select(a => a.CreatedByUserId)).Distinct().ToList();
        var teachers = (await platform.Memberships.AsNoTracking()
                .Where(m => m.OrganizationId == organizationId && m.Status == MembershipStatus.Active && userIds.Contains(m.UserId))
                .Select(m => new { m.UserId, m.Roles }).ToListAsync(cancellationToken))
            .Where(m => m.Roles.HasFlag(OrganizationRole.Teacher)).Select(m => m.UserId).ToHashSet();
        var names = await platform.Users.IgnoreQueryFilters().AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, Name = u.FullName == "" ? u.UserName! : u.FullName }).ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);

        var result = new Dictionary<Guid, (Guid, string)>();
        foreach (var author in authors)
        {
            var assignment = assigned.FirstOrDefault(a => a.CourseId == author.Id);
            var id = assignment?.TeacherUserId ?? author.CreatedByUserId;
            if ((assignment is not null || teachers.Contains(id)) && names.TryGetValue(id, out var name))
                result[author.Id] = (id, name);
        }
        return result;
    }
}
