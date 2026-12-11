using System.Text;

namespace AqlamAcademy.Infrastructure.Persistence.Videos;

/// <summary>Content-Disposition values for stored files.</summary>
public static class ContentDispositions
{
    public static string For(string? attachmentName)
    {
        if (string.IsNullOrWhiteSpace(attachmentName))
            return "inline";
        var clean = new string(attachmentName.Where(c => !char.IsControl(c) && c != '"' && c != '\\').ToArray());
        var ascii = new string(clean.Select(c => c is >= ' ' and <= '~' ? c : '_').ToArray());
        return $"attachment; filename=\"{ascii}\"; filename*=UTF-8''{Uri.EscapeDataString(clean)}";
    }
}
