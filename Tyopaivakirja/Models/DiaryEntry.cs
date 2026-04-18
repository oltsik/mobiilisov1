namespace Tyopaivakirja.Models;

public sealed class DiaryEntry
{
	public string Id { get; set; } = Guid.NewGuid().ToString("N");
	public string Project { get; set; } = "";
	public string Date { get; set; } = "";
	public string Dictation { get; set; } = "";
	public string GeneratedEntry { get; set; } = "";
	public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
