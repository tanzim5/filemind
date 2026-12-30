using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using FileMind.Core;

namespace FileMind;

/// <summary>Why listening could not work: "mic_denied", "no_mic", "model_missing", "busy", "starting" or "internal".</summary>
public sealed class SpeechException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed record SpeechResult(string Text, Understood? Understood);

/// <summary>Talk to search. The microphone is streamed to the engine, which reads it with TinyASR on this PC: the words
/// appear while you speak (<see cref="Partial"/>), and when you pause the final text comes back already understood
/// (dates, colours, sizes...). Nothing leaves the PC.</summary>
public sealed class SpeechInput : IDisposable
{
    private MicStream? _mic;
    private Channel<(byte[] Data, bool IsText)>? _outgoing;
    private CancellationTokenSource? _cancel;
    private volatile bool _cancelled;
    private static bool _usedBefore;
    private CancellationTokenSource? _preparing;
    private string? _checkedLanguage;
    private async Task<bool> PrepareAsync(ApiClient api, Microsoft.UI.Xaml.XamlRoot root, Action<string> status)
    {
        var language = AppRuntime.Current.Settings.TinyLanguage;
        if (_checkedLanguage == language) return true;
        using var cancel = _preparing = new CancellationTokenSource();
        try
        {
            status("Checking TinyASR...");
            var state = await api.PrepareVoiceModelAsync(language, false, cancel.Token);
            if (!state.Ready && state.Error == "missing")
            {
                var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog {
                    XamlRoot = root, Title = "Repair voice search?",
                    Content = "TinyASR language data is missing or damaged. Download up to 38 MB from GitHub and verify it on this PC? The microphone stays off during setup.",
                    PrimaryButtonText = "Download", CloseButtonText = "Cancel"
                };
                if (await dialog.ShowAsync() != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary || cancel.IsCancellationRequested) return false;
                status("Downloading and checking TinyASR...");
                state = await api.PrepareVoiceModelAsync(language, true, cancel.Token);
                if (state.Ready)
                    throw new SpeechException("repaired", "Voice search is ready. Tap the microphone to speak.");
            }
            if (!state.Ready)
                throw new SpeechException(state.Error, state.Error switch {
                    "download" => "Download failed. Check your connection and tap the microphone to retry.",
                    "language" => "Choose a TinyASR language in Settings.",
                    _ => "TinyASR could not load. Reinstall File Mind or select Windows speech in Settings."
                });
            _checkedLanguage = language;
            return !cancel.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        { throw new SpeechException("download", "Voice setup did not respond. Try again when File Mind is ready."); }
        finally { _preparing = null; }
    }


    /// <summary>The words so far: the ones that are settled, and the ones that may still change (raised off the UI thread).</summary>
    public event Action<string, string>? Partial;
    /// <summary>True while a voice is heard.</summary>
    public event Action<bool>? Speech;
    /// <summary>One thought is finished and there may be more to come (only when listening with keep).</summary>
    public event Action<SpeechResult>? Thought;
    /// <summary>Microphone loudness 0 to 1, about 30 times a second, for the pulse around the microphone.</summary>
    public event Action<double>? Level;

    public bool IsListening { get; private set; }

    /// <summary>Someone may be about to speak (the pointer is on the microphone, or the launcher opened and voice was used
    /// before): the engine gets its voice model ready, so the first words appear at once.</summary>
    public static void GetReady(bool certain = true)
    {
        if (!certain && !_usedBefore || AppRuntime.Current.Settings.VoiceEngine == "windows" || AppRuntime.Current.Api is not { } api) return;
        if (AppRuntime.Current.Settings.TinyLanguage == "bn") return;
        _ = Task.Run(async () => { try { await api.WarmVoiceAsync(); } catch (Exception) { /* it loads when needed instead */ } });
    }

    /// <summary>Listens for one spoken question. Returns when the person pauses (or <see cref="Stop"/>); empty text when cancelled.
    /// With <paramref name="keep"/> a pause is only a pause: every thought is raised as <see cref="Thought"/> and listening goes on
    /// until it stays quiet for a while.</summary>
    public async Task<SpeechResult> ListenAsync(Microsoft.UI.Xaml.XamlRoot root, Action<string> status, bool keep = false)
    {
        if (IsListening) throw new SpeechException("busy", "Already listening.");
        _usedBefore = true;
        if (AppRuntime.Current.Settings.VoiceEngine == "windows") return await ListenWindowsAsync(keep);
        var api = AppRuntime.Current.Api ?? throw new SpeechException("starting", "File Mind is still starting.");
        IsListening = true; _cancelled = false;
        // Everything below runs off the UI thread; only the events reach it.
        try
        {
            if (!await PrepareAsync(api, root, status) || _cancelled) return new SpeechResult("", null);
            status("Listening...");
            return await Task.Run(() => ListenEngineAsync(api, keep));
        }
        catch (SpeechException ex) when (ex.Code is "tiny_unavailable" or "model_missing")
        {
            _checkedLanguage = null;
            throw new SpeechException("runtime", "TinyASR could not load. Tap to check again or reinstall File Mind.");
        }
        finally { IsListening = false; }
    }

    private async Task<SpeechResult> ListenEngineAsync(ApiClient api, bool keep)
    {
        var patience = TimeSpan.FromSeconds(40);              // for one thought: the engine ends it after 15 seconds itself
        using var timeout = _cancel = new CancellationTokenSource(patience);
        using var ws = new ClientWebSocket();
        ws.Options.Proxy = null; // The authenticated speech endpoint is always on loopback.
        using var mic = _mic = new MicStream();
        // The microphone opens at the same moment as the connection. What is said before the engine answers waits here, so
        // not a syllable is lost.
        var outgoing = _outgoing = Channel.CreateUnbounded<(byte[] Data, bool IsText)>(new() { SingleReader = true });
        outgoing.Writer.TryWrite((Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, object>(FileQuery.Clock()) { ["type"] = "start", ["keep"] = keep, ["pause_ms"] = AppRuntime.Current.Settings.VoicePauseMs })), true));
        mic.Level += l => Level?.Invoke(l);
        mic.Chunk += pcm => outgoing.Writer.TryWrite((pcm, false));
        try
        {
            var opening = mic.StartAsync();
            var settings = AppRuntime.Current.Settings;
            var uri = api.VoiceStreamUri;
            if (settings.VoiceEngine == "tinyasr")
                uri = new Uri(uri.AbsoluteUri + "&tiny=" + Uri.EscapeDataString(settings.TinyLanguage));
            var connecting = ws.ConnectAsync(uri, timeout.Token);
            await opening;                                    // a microphone that is missing or off is the more useful thing to say
            try { await connecting; }
            catch (Exception ex) when (!_cancelled && ex is WebSocketException or HttpRequestException)
            { App.Log("voice", ex, "connect failed"); throw new SpeechException("starting", "File Mind is still starting."); }
            var sending = SendAsync(ws, outgoing.Reader, timeout.Token);

            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (ws.State == WebSocketState.Open)
            {
                message.SetLength(0);
                ValueWebSocketReceiveResult r;
                do
                {
                    r = await ws.ReceiveAsync(buffer.AsMemory(), timeout.Token);
                    if (r.MessageType == WebSocketMessageType.Close) return new SpeechResult("", null);
                    message.Write(buffer, 0, r.Count);
                } while (!r.EndOfMessage);

                using var doc = JsonDocument.Parse(message.GetBuffer().AsMemory(0, (int)message.Length));
                var root = doc.RootElement;
                switch (root.GetProperty("type").GetString())
                {
                    case "partial": Partial?.Invoke(root.GetProperty("stable").GetString() ?? "", root.GetProperty("tentative").GetString() ?? ""); break;
                    case "speech": Speech?.Invoke(root.GetProperty("on").GetBoolean()); break;
                    case "error": App.Log("voice", null, "engine error " + root.GetProperty("code").GetString()); throw new SpeechException(root.GetProperty("code").GetString() ?? "internal", root.GetProperty("message").GetString() ?? "");
                    case "final":
                        var text = root.GetProperty("text").GetString() ?? "";
                        Understood? u = root.TryGetProperty("understood", out var uv) && uv.ValueKind == JsonValueKind.Object ? uv.Deserialize<Understood>() : null;
                        if (!root.TryGetProperty("more", out var more) || !more.GetBoolean()) return new SpeechResult(text, u);
                        timeout.CancelAfter(patience);
                        Thought?.Invoke(new SpeechResult(text, u));
                        break;
                }
            }
            return new SpeechResult("", null);
        }
        catch (OperationCanceledException) { return new SpeechResult("", null); }
        catch (WebSocketException) when (_cancelled) { return new SpeechResult("", null); }
        catch (WebSocketException wx) { App.Log("voice", wx, "connection dropped"); throw new SpeechException("internal", "The voice connection dropped."); }
        finally
        {
            outgoing.Writer.TryComplete();
            _mic = null; _outgoing = null; _cancel = null;
        }
    }

    /// <summary>Sends what is waiting, in order; sound that piled up goes out as one message.</summary>
    private static async Task SendAsync(ClientWebSocket ws, ChannelReader<(byte[] Data, bool IsText)> outgoing, CancellationToken ct)
    {
        try
        {
            using var sound = new MemoryStream();
            while (await outgoing.WaitToReadAsync(ct))
            {
                sound.SetLength(0);
                while (outgoing.TryRead(out var item))
                {
                    if (!item.IsText) { sound.Write(item.Data); continue; }
                    if (sound.Length > 0) { await ws.SendAsync(sound.GetBuffer().AsMemory(0, (int)sound.Length), WebSocketMessageType.Binary, true, ct); sound.SetLength(0); }
                    await ws.SendAsync(item.Data.AsMemory(), WebSocketMessageType.Text, true, ct);
                }
                if (sound.Length > 0) await ws.SendAsync(sound.GetBuffer().AsMemory(0, (int)sound.Length), WebSocketMessageType.Binary, true, ct);
            }
        }
        catch (Exception) { /* the receiving side reports a dropped connection */ }
    }

    private Windows.Media.SpeechRecognition.SpeechRecognizer? _win;

    /// <summary>Windows' own dictation: no download, words appear as you speak. Windows may send the audio to Microsoft to read it.</summary>
    private async Task<SpeechResult> ListenWindowsAsync(bool keep)
    {
        var api = AppRuntime.Current.Api ?? throw new SpeechException("starting", "File Mind is still starting.");
        IsListening = true; _cancelled = false;
        var done = new TaskCompletionSource<Windows.Media.SpeechRecognition.SpeechRecognitionResultStatus?>();
        var text = new StringBuilder();
        try
        {
            var rec = new Windows.Media.SpeechRecognition.SpeechRecognizer();
            _win = rec;
            rec.Constraints.Add(new Windows.Media.SpeechRecognition.SpeechRecognitionTopicConstraint(Windows.Media.SpeechRecognition.SpeechRecognitionScenario.Dictation, "dictation"));
            var compiled = await rec.CompileConstraintsAsync();
            if (compiled.Status != Windows.Media.SpeechRecognition.SpeechRecognitionResultStatus.Success) throw new SpeechException("internal", "Windows speech could not start.");
            rec.ContinuousRecognitionSession.AutoStopSilenceTimeout = TimeSpan.FromSeconds(keep ? 6 : 1.5);
            rec.HypothesisGenerated += (_, a) => Partial?.Invoke(text.ToString().Trim(), a.Hypothesis.Text);
            rec.ContinuousRecognitionSession.ResultGenerated += (session, a) =>
            {
                if (a.Result.Status == Windows.Media.SpeechRecognition.SpeechRecognitionResultStatus.Success && !string.IsNullOrWhiteSpace(a.Result.Text))
                {
                    if (keep) _ = RaiseAsync(a.Result.Text.Trim());
                    else { text.Append(' ').Append(a.Result.Text); Partial?.Invoke(text.ToString().Trim(), ""); }
                }
            };
            rec.ContinuousRecognitionSession.Completed += (_, a) => done.TrySetResult(a.Status switch
            {
                Windows.Media.SpeechRecognition.SpeechRecognitionResultStatus.MicrophoneUnavailable => Windows.Media.SpeechRecognition.SpeechRecognitionResultStatus.MicrophoneUnavailable,
                Windows.Media.SpeechRecognition.SpeechRecognitionResultStatus.NetworkFailure => Windows.Media.SpeechRecognition.SpeechRecognitionResultStatus.NetworkFailure,
                _ => null
            });
            await rec.ContinuousRecognitionSession.StartAsync();
            async Task RaiseAsync(string thought)
            {
                Understood? read = null;
                try { read = await api.UnderstandAsync(thought); } catch (Exception) { }
                if (_cancelled) return;
                Thought?.Invoke(new SpeechResult(thought, read));
                if (read?.Command == "done") Stop();
            }
            var first = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(keep ? 300 : 30)));
            if (first != done.Task) { try { await rec.ContinuousRecognitionSession.StopAsync(); } catch (Exception) { } }
            else if (done.Task.Result is { } bad)
                throw bad == Windows.Media.SpeechRecognition.SpeechRecognitionResultStatus.MicrophoneUnavailable ? new SpeechException("no_mic", "No microphone.") : new SpeechException("speech_privacy", "Windows speech is off.");
            if (_cancelled) return new SpeechResult("", null);
            var said = text.ToString().Trim();
            Understood? u = null;
            if (said.Length > 0) { try { u = await api.UnderstandAsync(said); } catch (Exception) { } }
            return new SpeechResult(said, u);
        }
        catch (System.Runtime.InteropServices.COMException ex) when ((uint)ex.HResult == 0x80045509 || (uint)ex.HResult == 0x80131500)
        { throw new SpeechException("speech_privacy", "Windows speech is off."); }
        catch (UnauthorizedAccessException) { throw new SpeechException("mic_denied", "Microphone access is off for desktop apps."); }
        finally
        {
            IsListening = false;
            try { _win?.Dispose(); } catch (Exception) { }
            _win = null;
        }
    }

    /// <summary>Ends listening now; whatever was said so far is read and returned.</summary>
    public void Stop()
    {
        _preparing?.Cancel();
        if (_win is { } w) { _ = w.ContinuousRecognitionSession.StopAsync(); return; }
        _mic?.Dispose();
        _outgoing?.Writer.TryWrite((Encoding.UTF8.GetBytes("{\"type\":\"stop\"}"), true));
    }

    /// <summary>Stops listening and throws the words away.</summary>
    public void Cancel()
    {
        _cancelled = true;
        _preparing?.Cancel();
        if (_win is { } w) { _ = w.ContinuousRecognitionSession.CancelAsync(); return; }
        _mic?.Dispose();
        try { _cancel?.Cancel(); } catch (ObjectDisposedException) { }      // closing the connection tells the engine
    }

    public void Dispose() { try { _mic?.Dispose(); } catch (Exception) { } }
}
