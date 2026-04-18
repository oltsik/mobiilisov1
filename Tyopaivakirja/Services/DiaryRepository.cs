using System.Text.Json;
using Tyopaivakirja.Models;

namespace Tyopaivakirja.Services;

public sealed class DiaryRepository
{
	static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = true,
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
	};

	readonly string _path;
	readonly Lock _lock = new();

	public DiaryRepository()
	{
		_path = Path.Combine(FileSystem.AppDataDirectory, "tyopaivakirja_data.json");
	}

	public static IReadOnlyList<string> DefaultProjects { get; } =
	[
		"ERP-uudistus",
		"MES-kehitys",
		"Power BI -raportointi",
		"Integraatioprojekti",
	];

	DiaryDataFile LoadUnlocked()
	{
		try
		{
			if (!File.Exists(_path))
				return new DiaryDataFile { Projects = [.. DefaultProjects] };

			var json = File.ReadAllText(_path);
			var data = JsonSerializer.Deserialize<DiaryDataFile>(json, JsonOptions);
			if (data is null)
				return new DiaryDataFile { Projects = [.. DefaultProjects] };

			if (data.Projects.Count == 0)
				data.Projects = [.. DefaultProjects];

			return data;
		}
		catch
		{
			return new DiaryDataFile { Projects = [.. DefaultProjects] };
		}
	}

	void SaveUnlocked(DiaryDataFile data)
	{
		var dir = Path.GetDirectoryName(_path);
		if (!string.IsNullOrEmpty(dir))
			Directory.CreateDirectory(dir);

		File.WriteAllText(_path, JsonSerializer.Serialize(data, JsonOptions));
	}

	public (List<string> Projects, List<DiaryEntry> Entries) LoadAll()
	{
		lock (_lock)
		{
			var data = LoadUnlocked();
			return (data.Projects, data.Entries);
		}
	}

	public void SaveProjects(IReadOnlyList<string> projects)
	{
		lock (_lock)
		{
			var data = LoadUnlocked();
			data.Projects = projects.ToList();
			SaveUnlocked(data);
		}
	}

	public void SaveEntry(DiaryEntry entry)
	{
		lock (_lock)
		{
			var data = LoadUnlocked();
			data.Entries.Insert(0, entry);
			SaveUnlocked(data);
		}
	}

	public void DeleteEntry(string id)
	{
		lock (_lock)
		{
			var data = LoadUnlocked();
			data.Entries.RemoveAll(e => e.Id == id);
			SaveUnlocked(data);
		}
	}
}
