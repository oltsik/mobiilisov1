namespace Tyopaivakirja.Models;

public sealed class DiaryDataFile
{
	public List<string> Projects { get; set; } = [];
	public List<DiaryEntry> Entries { get; set; } = [];
}
