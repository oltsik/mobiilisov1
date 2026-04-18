using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tyopaivakirja.Services;

public sealed class OpenAiDiaryService
{
	static readonly JsonSerializerOptions ApiJson = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	};

	readonly HttpClient _http;

	public OpenAiDiaryService(HttpClient http)
	{
		_http = http;
		_http.Timeout = TimeSpan.FromMinutes(3);
	}

	public async Task<string> TranscribeFinnishAsync(string apiKey, string audioFilePath, CancellationToken cancellationToken = default)
	{
		var (uploadStream, uploadName) = await WhisperUploadAudio.OpenForUploadAsync(audioFilePath, cancellationToken).ConfigureAwait(false);
		await using (uploadStream)
		{
			using var content = new MultipartFormDataContent();
			// Älä aseta Content-Typeä tiedosto-osalle — väärä MIME + Windows-float-WAV aiheuttaa usein "invalid file format".
			var streamContent = new StreamContent(uploadStream);
			content.Add(streamContent, "file", uploadName);
			content.Add(new StringContent("whisper-1"), "model");
			content.Add(new StringContent("fi"), "language");

			using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/audio/transcriptions");
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
			request.Content = content;

			using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
			var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
			if (!response.IsSuccessStatusCode)
				throw new InvalidOperationException($"Whisper-virhe ({(int)response.StatusCode}): {body}");

			var parsed = JsonSerializer.Deserialize<WhisperResponse>(body, ApiJson);
			return parsed?.Text?.Trim() ?? "";
		}
	}

	public async Task<string> SummarizeToDiaryEntryAsync(
		string apiKey,
		string rawSpeechOrNotes,
		string projectName,
		DateTime entryDate,
		CancellationToken cancellationToken = default)
	{
		var culture = new System.Globalization.CultureInfo("fi-FI");
		var longDate = entryDate.ToString("dddd d. MMMM yyyy", culture);

		var system = $"""
			Olet apuri, joka tiivistää työpäiväkirjamerkinnän suomeksi.
			Tuota täsmälleen tämä rakenne (ei otsikoita, ei lainausmerkkejä koko tekstin ympärille):

			Rivi 1: Työskentelin projektissa {projectName} {longDate}.
			Tyhjä rivi
			Rivi alkaa: Päivän merkintä: [yksi selkeä, ammattimainen lause tai lyhyt kappale, joka tiivistää mitä tekijä kertoi].

			Säännöt:
			- Kieli: suomi.
			- Älä keksi faktoja; perusta vain annettuun puheeseen tai muistiinpanoihin.
			- Jos sisältö on hyvin lyhyt tai epäselvä, kirjoita silti kohtelias, lyhyt merkintä siitä mitä pystyit ymmärtämään.
			""";

		using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions");
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

		var payload = new ChatCompletionRequest
		{
			Model = "gpt-4o-mini",
			Messages =
			[
				new ChatMessage { Role = "system", Content = system },
				new ChatMessage { Role = "user", Content = rawSpeechOrNotes.Trim() },
			],
			Temperature = 0.3,
		};

		request.Content = new StringContent(JsonSerializer.Serialize(payload, ApiJson), Encoding.UTF8, "application/json");

		using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
		var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
		if (!response.IsSuccessStatusCode)
			throw new InvalidOperationException($"Chat-virhe ({(int)response.StatusCode}): {body}");

		var parsed = JsonSerializer.Deserialize<ChatCompletionResponse>(body, ApiJson);
		var text = parsed?.Choices?.FirstOrDefault()?.Message?.Content?.Trim();
		if (string.IsNullOrWhiteSpace(text))
			throw new InvalidOperationException("OpenAI ei palauttanut tekstiä.");

		return text;
	}

	sealed class WhisperResponse
	{
		public string? Text { get; set; }
	}

	sealed class ChatCompletionRequest
	{
		public string Model { get; set; } = "";
		public List<ChatMessage> Messages { get; set; } = [];
		public double Temperature { get; set; }
	}

	sealed class ChatMessage
	{
		public string Role { get; set; } = "";
		public string Content { get; set; } = "";
	}

	sealed class ChatCompletionResponse
	{
		public List<ChatChoice>? Choices { get; set; }
	}

	sealed class ChatChoice
	{
		public ChatChoiceMessage? Message { get; set; }
	}

	sealed class ChatChoiceMessage
	{
		public string? Content { get; set; }
	}
}
