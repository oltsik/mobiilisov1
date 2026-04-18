using System.Globalization;
using System.Text;
using Microsoft.Maui.ApplicationModel;
using Plugin.Maui.Audio;
using AudioEncoding = Plugin.Maui.Audio.Encoding;
using Tyopaivakirja.Models;
using Tyopaivakirja.Services;

namespace Tyopaivakirja;

public partial class MainPage : ContentPage
{
	const string ApiKeyStorageKey = "tyopaivakirja_openai_key";

	readonly DiaryRepository _repository;
	readonly OpenAiDiaryService _openAi;
	readonly IAudioManager _audioManager;

	List<string> _projects = [];
	bool _isRecording;
	bool _startingRecording;
	IAudioRecorder? _recorder;
	string? _recordingPath;

	public MainPage(DiaryRepository repository, OpenAiDiaryService openAi, IAudioManager audioManager)
	{
		InitializeComponent();
		_repository = repository;
		_openAi = openAi;
		_audioManager = audioManager;
		EntryDatePicker.Date = DateTime.Today;
		DictationEditor.TextChanged += (_, _) => UpdateSaveButtonState();
		GeneratedEditor.TextChanged += (_, _) => UpdateSaveButtonState();
	}

	protected override async void OnAppearing()
	{
		base.OnAppearing();
		try
		{
			var key = await SecureStorage.Default.GetAsync(ApiKeyStorageKey).ConfigureAwait(true);
			if (!string.IsNullOrEmpty(key))
				ApiKeyEntry.Text = key;
		}
		catch
		{
			/* ignore */
		}

		ReloadData();
	}

	void ReloadData()
	{
		var (projects, entries) = _repository.LoadAll();
		_projects = projects.ToList();
		ProjectPicker.ItemsSource = null;
		ProjectPicker.ItemsSource = _projects;
		if (_projects.Count > 0)
			ProjectPicker.SelectedItem = _projects[0];

		RefreshEntriesList(entries);
		UpdateSaveButtonState();
	}

	void RefreshEntriesList(IReadOnlyList<DiaryEntry> entries)
	{
		var rows = entries
			.OrderByDescending(e => e.CreatedAt)
			.Select(e => new DiaryEntryRow(e))
			.ToList();
		EntriesCollection.ItemsSource = rows;
		EntriesCountLabel.Text = $"Yhteensä {entries.Count} tallennettua merkintää.";
		ExportButton.IsEnabled = entries.Count > 0;
	}

	void UpdateSaveButtonState()
	{
		SaveEntryButton.IsEnabled = !string.IsNullOrWhiteSpace(GeneratedEditor.Text);
	}

	async Task<string?> GetApiKeyOrAlertAsync()
	{
		var key = ApiKeyEntry.Text?.Trim();
		if (!string.IsNullOrEmpty(key))
			return key;

		try
		{
			key = await SecureStorage.Default.GetAsync(ApiKeyStorageKey).ConfigureAwait(true);
		}
		catch
		{
			key = null;
		}

		if (string.IsNullOrWhiteSpace(key))
		{
			await DisplayAlertAsync("API-avain puuttuu", "Syötä OpenAI API -avain ja tallenna se.", "OK").ConfigureAwait(true);
			return null;
		}

		return key;
	}

	async void OnSaveApiKeyClicked(object? sender, EventArgs e)
	{
		var key = ApiKeyEntry.Text?.Trim();
		if (string.IsNullOrWhiteSpace(key))
		{
			await DisplayAlertAsync("Tyhjä avain", "Syötä kelvollinen API-avain.", "OK").ConfigureAwait(true);
			return;
		}

		try
		{
			await SecureStorage.Default.SetAsync(ApiKeyStorageKey, key).ConfigureAwait(true);
			await DisplayAlertAsync("Tallennettu", "API-avain tallennettiin laitteen suojattuun säilöön.", "OK").ConfigureAwait(true);
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Virhe", ex.Message, "OK").ConfigureAwait(true);
		}
	}

	void OnAddProjectClicked(object? sender, EventArgs e)
	{
		var name = NewProjectEntry.Text?.Trim();
		if (string.IsNullOrWhiteSpace(name))
			return;

		if (!_projects.Contains(name, StringComparer.OrdinalIgnoreCase))
		{
			_projects.Add(name);
			_repository.SaveProjects(_projects);
		}

		ProjectPicker.ItemsSource = null;
		ProjectPicker.ItemsSource = _projects;
		ProjectPicker.SelectedItem = name;
		NewProjectEntry.Text = "";
	}

	void OnNewProjectCompleted(object? sender, EventArgs e)
	{
		OnAddProjectClicked(sender, e);
	}

	async void OnDeleteProjectClicked(object? sender, EventArgs e)
	{
		if (ProjectPicker.SelectedItem is not string selected || string.IsNullOrEmpty(selected))
			return;

		if (_projects.Count <= 1)
		{
			await DisplayAlertAsync("Ei voi poistaa", "Viimeistä projektia ei voi poistaa.", "OK").ConfigureAwait(true);
			return;
		}

		var ok = await DisplayAlertAsync(
			"Vahvista",
			$"Poistetaanko projekti \"{selected}\" projektivalikosta? Vanhoja merkintöjä ei poisteta.",
			"Poista",
			"Peruuta").ConfigureAwait(true);

		if (!ok)
			return;

		var idx = _projects.IndexOf(selected);
		_projects.Remove(selected);
		_repository.SaveProjects(_projects);
		ProjectPicker.ItemsSource = null;
		ProjectPicker.ItemsSource = _projects;
		var next = Math.Min(Math.Max(idx, 0), _projects.Count - 1);
		if (_projects.Count > 0)
			ProjectPicker.SelectedItem = _projects[next];

		RecordHintLabel.Text = $"Projekti \"{selected}\" poistettiin listasta.";
	}

	/// <summary>
	/// Palauttaa polun väliaikaiseen WAV-tiedostoon. Varmistaa kansion (Cache/AppData), muuten Windows/MSIX voi heittää
	/// FileNotFoundException / "unable to find specified file".
	/// </summary>
	static string CreateRecordingFilePath()
	{
		var root = FileSystem.CacheDirectory;
		if (string.IsNullOrWhiteSpace(root))
			root = FileSystem.AppDataDirectory;
		var dir = Path.Combine(root, "Tyopaivakirja", "recordings");
		Directory.CreateDirectory(dir);
		return Path.Combine(dir, $"tyopaivakirja_{Guid.NewGuid():N}.wav");
	}

	/// <summary>
	/// Tyhjentää edellisen tallentimen, jotta StartAsync ei osu jo käynnissä olevaan sessioon.
	/// </summary>
	async Task DisposeStaleRecorderAsync()
	{
		if (_recorder is null)
			return;

		try
		{
			if (_recorder.IsRecording)
				await _recorder.StopAsync().ConfigureAwait(true);
		}
		catch
		{
			/* ignore */
		}

		_recorder = null;
		if (!string.IsNullOrEmpty(_recordingPath))
		{
			TryDeleteFile(_recordingPath);
			_recordingPath = null;
		}

		_isRecording = false;
	}

	async void OnRecordClicked(object? sender, EventArgs e)
	{
		if (_isRecording)
		{
			await StopRecordingAndProcessAsync().ConfigureAwait(true);
			return;
		}

		if (_startingRecording)
			return;

		_startingRecording = true;
		try
		{
			var status = await Permissions.RequestAsync<Permissions.Microphone>().ConfigureAwait(true);
			if (status != PermissionStatus.Granted)
			{
				await DisplayAlertAsync("Mikrofoni", "Mikrofonilupa vaaditaan nauhoitukseen.", "OK").ConfigureAwait(true);
				return;
			}

			try
			{
				// Älä kutsu StartAsync kahta kertaa samalle tallentimelle: ensimmäinen voi jo käynnistää nauhoituksen,
				// jolloin toinen kutsu heittää "nauhoitus on jo käynnissä".
				await DisposeStaleRecorderAsync().ConfigureAwait(true);

				_recorder = _audioManager.CreateRecorder();
				if (!_recorder.CanRecordAudio)
				{
					await DisplayAlertAsync("Nauhoitus", "Tällä laitteella ei voi nauhoittaa ääntä.", "OK").ConfigureAwait(true);
					return;
				}

				var options = new AudioRecorderOptions
				{
					Encoding = AudioEncoding.Wav,
					BitDepth = BitDepth.Pcm16bit,
					Channels = ChannelType.Mono,
					SampleRate = 44100,
					ThrowIfNotSupported = false,
				};

				// Windows (MSIX): oma tallennuspolku johtaa usein FileNotFoundExceptioniin; plugari kirjoittaa kelvolliseen väliaikaistiedostoon.
				// Android/iOS: eksplisiittinen polku (CreateRecordingFilePath).
				if (OperatingSystem.IsWindows())
				{
					_recordingPath = null;
					await _recorder.StartAsync(options).ConfigureAwait(true);
				}
				else
				{
					_recordingPath = CreateRecordingFilePath();
					await _recorder.StartAsync(_recordingPath, options).ConfigureAwait(true);
				}

				_isRecording = true;
				RecordButton.Text = "Lopeta ja lähetä OpenAI:lle";
				RecordButton.BackgroundColor = Color.FromArgb("#DC2626");
				RecordStatusLabel.Text = "Nauhoitetaan…";
				RecordHintLabel.Text = "Puhu vapaasti. Lopeta painamalla punaista nappia.";
			}
			catch (Exception ex)
			{
				await DisposeStaleRecorderAsync().ConfigureAwait(true);
				RecordStatusLabel.Text = "Nauhoitus epäonnistui";
				RecordHintLabel.Text = ex.Message;
				await DisplayAlertAsync("Nauhoitusvirhe", ex.Message, "OK").ConfigureAwait(true);
			}
		}
		finally
		{
			_startingRecording = false;
		}
	}

	async Task StopRecordingAndProcessAsync()
	{
		if (_recorder is null || !_isRecording)
			return;

		_isRecording = false;
		RecordButton.IsEnabled = false;

		string? path = null;
		var expectedPath = _recordingPath;
		_recordingPath = null;
		try
		{
			var source = await _recorder.StopAsync().ConfigureAwait(true);
			if (!string.IsNullOrEmpty(expectedPath) && File.Exists(expectedPath))
				path = expectedPath;
			else if (source is FileAudioSource fileAudio)
				path = fileAudio.GetFilePath();
		}
		catch (Exception ex)
		{
			ResetRecordUi();
			await DisplayAlertAsync("Nauhoitus", ex.Message, "OK").ConfigureAwait(true);
			return;
		}
		finally
		{
			_recorder = null;
		}

		ResetRecordUi();
		RecordButton.IsEnabled = true;

		if (string.IsNullOrEmpty(path) || !File.Exists(path))
		{
			await DisplayAlertAsync("Tiedosto", "Nauhoitetun tiedoston polkua ei löytynyt.", "OK").ConfigureAwait(true);
			return;
		}

		var apiKey = await GetApiKeyOrAlertAsync().ConfigureAwait(true);
		if (apiKey is null)
		{
			TryDeleteFile(path);
			return;
		}

		SetBusy(true, "Lähetetään OpenAI:lle…");
		try
		{
			var transcript = await _openAi.TranscribeFinnishAsync(apiKey, path, CancellationToken.None).ConfigureAwait(true);
			TryDeleteFile(path);
			path = null;

			if (string.IsNullOrWhiteSpace(transcript))
			{
				await DisplayAlertAsync("Whisper", "Puhetta ei tunnistettu. Kokeile uudelleen tai kirjoita teksti.", "OK").ConfigureAwait(true);
				return;
			}

			DictationEditor.Text = transcript.Trim();
			await RunSummarizeAsync(apiKey, transcript).ConfigureAwait(true);
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("OpenAI", ex.Message, "OK").ConfigureAwait(true);
		}
		finally
		{
			if (path is not null)
				TryDeleteFile(path);
			SetBusy(false);
		}
	}

	void ResetRecordUi()
	{
		RecordButton.Text = "Aloita nauhoitus";
		RecordButton.BackgroundColor = Color.FromArgb("#2563EB");
		RecordStatusLabel.Text = "Valmis nauhoitukseen";
	}

	static void TryDeleteFile(string path)
	{
		try
		{
			if (File.Exists(path))
				File.Delete(path);
		}
		catch
		{
			/* ignore */
		}
	}

	void SetBusy(bool busy, string? message = null)
	{
		BusyOverlay.IsVisible = busy;
		if (!string.IsNullOrEmpty(message))
			BusyLabel.Text = message;
	}

	async void OnSummarizeTextClicked(object? sender, EventArgs e)
	{
		var text = DictationEditor.Text?.Trim();
		if (string.IsNullOrWhiteSpace(text))
		{
			await DisplayAlertAsync("Teksti puuttuu", "Kirjoita tai nauhoita ensin sisältö.", "OK").ConfigureAwait(true);
			return;
		}

		var apiKey = await GetApiKeyOrAlertAsync().ConfigureAwait(true);
		if (apiKey is null)
			return;

		SetBusy(true, "Tiivistetään OpenAI:lla…");
		try
		{
			await RunSummarizeAsync(apiKey, text).ConfigureAwait(true);
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("OpenAI", ex.Message, "OK").ConfigureAwait(true);
		}
		finally
		{
			SetBusy(false);
		}
	}

	async Task RunSummarizeAsync(string apiKey, string rawText)
	{
		if (ProjectPicker.SelectedItem is not string project || string.IsNullOrWhiteSpace(project))
		{
			await DisplayAlertAsync("Projekti", "Valitse ensin projekti.", "OK").ConfigureAwait(true);
			return;
		}

		var date = EntryDatePicker.Date ?? DateTime.Today;
		var result = await _openAi.SummarizeToDiaryEntryAsync(apiKey, rawText, project, date).ConfigureAwait(true);
		GeneratedEditor.Text = result;
		RecordHintLabel.Text = "Merkintä tiivistettiin. Tarkista teksti ja tallenna.";
	}

	async void OnSaveEntryClicked(object? sender, EventArgs e)
	{
		var generated = GeneratedEditor.Text?.Trim();
		if (string.IsNullOrWhiteSpace(generated))
			return;

		if (ProjectPicker.SelectedItem is not string project || string.IsNullOrWhiteSpace(project))
		{
			await DisplayAlertAsync("Projekti", "Valitse projekti.", "OK").ConfigureAwait(true);
			return;
		}

		var dateOnly = DateOnly.FromDateTime(EntryDatePicker.Date ?? DateTime.Today);
		var entry = new DiaryEntry
		{
			Project = project,
			Date = dateOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
			Dictation = DictationEditor.Text?.Trim() ?? "",
			GeneratedEntry = generated,
			CreatedAt = DateTime.UtcNow,
		};

		_repository.SaveEntry(entry);
		ReloadData();

		DictationEditor.Text = "";
		GeneratedEditor.Text = "";
		RecordStatusLabel.Text = "Merkintä tallennettu";
		RecordHintLabel.Text = "Merkintä lisättiin päiväkirjaan.";
		UpdateSaveButtonState();
	}

	void OnClearDraftClicked(object? sender, EventArgs e)
	{
		DictationEditor.Text = "";
		GeneratedEditor.Text = "";
		if (_isRecording && _recorder is not null)
		{
			_recordingPath = null;
			_ = _recorder.StopAsync();
			_isRecording = false;
			_recorder = null;
			ResetRecordUi();
		}

		UpdateSaveButtonState();
	}

	async void OnExportClicked(object? sender, EventArgs e)
	{
		var (_, entries) = _repository.LoadAll();
		if (entries.Count == 0)
			return;

		var culture = new CultureInfo("fi-FI");
		var sorted = entries.OrderBy(en => en.Date).ToList();
		var sb = new StringBuilder();
		for (var i = 0; i < sorted.Count; i++)
		{
			var entry = sorted[i];
			var dateLine = DateOnly.TryParse(entry.Date, CultureInfo.InvariantCulture, out var d)
				? d.ToString("dddd d. MMMM yyyy", culture)
				: entry.Date;
			sb.AppendLine($"=== Merkintä {i + 1} ===");
			sb.AppendLine($"Projekti: {entry.Project}");
			sb.AppendLine($"Päivä: {dateLine}");
			sb.AppendLine($"Tallennettu: {entry.CreatedAt.ToLocalTime():g}");
			sb.AppendLine();
			sb.AppendLine(entry.GeneratedEntry);
			sb.AppendLine();
		}

		var fileName = $"tyopaivakirja_{DateTime.Now:yyyy-MM-dd}.txt";
		var path = Path.Combine(FileSystem.CacheDirectory, fileName);
		await File.WriteAllTextAsync(path, sb.ToString(), System.Text.Encoding.UTF8).ConfigureAwait(true);

		await Share.Default.RequestAsync(new ShareFileRequest
		{
			Title = "Työpäiväkirja",
			File = new ShareFile(path),
		}).ConfigureAwait(true);
	}

	async void OnDeleteEntryClicked(object? sender, EventArgs e)
	{
		if (sender is not Button { CommandParameter: DiaryEntryRow row })
			return;

		var ok = await DisplayAlertAsync("Poista merkintä", "Haluatko varmasti poistaa tämän merkinnän?", "Poista", "Peruuta").ConfigureAwait(true);
		if (!ok)
			return;

		_repository.DeleteEntry(row.Model.Id);
		ReloadData();
	}
}
