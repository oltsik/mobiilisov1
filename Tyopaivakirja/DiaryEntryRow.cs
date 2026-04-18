using System.Globalization;
using Tyopaivakirja.Models;

namespace Tyopaivakirja;

public sealed class DiaryEntryRow(DiaryEntry entry)
{
	public DiaryEntry Model { get; } = entry;
	public string Project => Model.Project;
	public string GeneratedEntry => Model.GeneratedEntry;

	public string DateDisplay
	{
		get
		{
			if (DateOnly.TryParse(Model.Date, CultureInfo.InvariantCulture, out var d))
				return d.ToString("dddd d. MMMM yyyy", new CultureInfo("fi-FI"));
			return Model.Date;
		}
	}

	public string SavedDisplay =>
		$"Tallennettu {Model.CreatedAt.ToLocalTime():g}";
}
