using System.Net.Http.Json;
using System.Text.Json;

namespace FileMind.Core;

/// <summary>The engine's own message when a request fails (FastAPI puts it in "detail").</summary>
public sealed class EngineException(string message, int status) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>Typed client for the engine's local HTTP API.</summary>
public sealed class ApiClient(Uri baseUri, string token = "") : IDisposable
{
    // The token proves to the engine that a request comes from this app and not from a web page.
    private readonly HttpClient _http = Make(baseUri, token);

    private static HttpClient Make(Uri baseUri, string token)
    {
        var http = new HttpClient { BaseAddress = baseUri, Timeout = TimeSpan.FromMinutes(2) };
        if (token.Length > 0) http.DefaultRequestHeaders.Add("X-FileMind-Token", token);
        return http;
    }

    public Uri BaseUri => baseUri;
    /// <summary>Where live dictation connects (a WebSocket; the token proves it is this app).</summary>
    public Uri VoiceStreamUri => new UriBuilder(baseUri) { Scheme = "ws", Path = "/api/voice/stream", Query = "fm_token=" + Uri.EscapeDataString(token) }.Uri;
    public Task<VoiceModelState> GetVoiceModelAsync(CancellationToken ct = default) => GetAsync<VoiceModelState>("/api/voice/model", ct);
    public Task<VoiceModelState> PrepareVoiceModelAsync(string language, bool repair, CancellationToken ct = default) => PostAsync<VoiceModelState>($"/api/voice/model?lang={Uri.EscapeDataString(language)}&repair={(repair ? 1 : 0)}", null, ct);
    /// <summary>Tells the engine someone is about to speak. Answers at once; the model loads behind the scenes.</summary>
    public Task WarmVoiceAsync(CancellationToken ct = default) => PostAsync<JsonElement>("/api/voice/warm", null, ct);
    // Pictures and media are fetched by Windows itself (no custom headers), so their addresses carry the token.
    private string TokenQuery(char first) => token.Length > 0 ? $"{first}fm_token={Uri.EscapeDataString(token)}" : "";
    public Uri ThumbUri(int id) => new(baseUri, $"/api/thumb/{id}{TokenQuery('?')}");
    public Uri FileUri(int id) => new(baseUri, $"/api/file/{id}{TokenQuery('?')}");

    public Task<ModelStatus> GetModelAsync(CancellationToken ct = default) => GetAsync<ModelStatus>("/api/model", ct);
    public Task<ModelStatus> StartModelDownloadAsync(CancellationToken ct = default) => PostAsync<ModelStatus>("/api/model/download", null, ct);
    public Task<List<WorkGroup>> GroupsAsync() => PostAsync<List<WorkGroup>>("/api/workspace/groups", new { }, default);
    public Task<SearchResult> ResolvePathsAsync(IEnumerable<string> paths) => PostAsync<SearchResult>("/api/workspace/files", new { paths }, default);
    public Task<SearchResult> ResolveAsync(IEnumerable<int> ids) => PostAsync<SearchResult>("/api/workspace/files", new { ids }, default);
    public Task<MomentHits> TranscriptSearchAsync(string q) => PostAsync<MomentHits>("/api/workspace/transcripts", new { q }, default);
    public Task<IndexOptions> IndexOptionsAsync(IndexOptions? options = null) =>
        PostAsync<IndexOptions>("/api/workspace/indexing", (object?)options ?? new { }, default);

    public Task<List<FolderGroup>> GetDirectoriesAsync(CancellationToken ct = default) => GetAsync<List<FolderGroup>>("/api/directories", ct);
    public Task<List<RootFolder>> GetRootsAsync(CancellationToken ct = default) => GetAsync<List<RootFolder>>("/api/roots", ct);
    /// <summary>Asks the engine to forget files that are no longer on disk: just these, or every one of them when none are named.</summary>
    public Task<Reconciled> ReconcileAsync(IReadOnlyCollection<string>? paths = null, CancellationToken ct = default) =>
        PostAsync<Reconciled>("/api/reconcile", paths is null ? null : new { paths }, ct);
    public Task<IndexState> GetStatusAsync(CancellationToken ct = default) => GetAsync<IndexState>("/api/status", ct);
    public async Task<Dictionary<string, int>> GetFormatsAsync(CancellationToken ct = default) =>
        (await GetAsync<Dictionary<string, Dictionary<string, int>>>("/api/formats", ct))["formats"];

    public Task<LibraryStats> GetStatsAsync(CancellationToken ct = default) => GetAsync<LibraryStats>("/api/stats", ct);

    public Task BackupAsync() => PostAsync<JsonElement>("/api/catalogue/backup", null, CancellationToken.None);
    public Task AddRootAsync(string path, CancellationToken ct = default) => PostAsync<JsonElement>("/api/roots", new { path }, ct);
    public async Task RemoveRootAsync(int id, CancellationToken ct = default)
    {
        using var response = await _http.DeleteAsync($"/api/roots/{id}", ct);
        if (!response.IsSuccessStatusCode) throw new EngineException(await ReadErrorAsync(response), (int)response.StatusCode);
    }
    public Task ReindexAsync(int id, CancellationToken ct = default) => PostAsync<JsonElement>($"/api/roots/{id}/index", null, ct);
    /// <summary>Looks only where something changed: in these folders, and in these ones with everything below them.</summary>
    public Task ReindexAsync(int id, IEnumerable<string> folders, IEnumerable<string> trees, CancellationToken ct = default) =>
        PostAsync<JsonElement>($"/api/roots/{id}/index", new { folders, trees }, ct);
    public Task StopIndexingAsync(CancellationToken ct = default) => PostAsync<JsonElement>("/api/index/stop", null, ct);
    public Task RevealAsync(int id, CancellationToken ct = default) => PostAsync<JsonElement>($"/api/reveal/{id}", null, ct);

    public Task<FilesPage> GetFilesAsync(FileQuery query, int limit, int offset, CancellationToken ct = default) =>
        GetAsync<FilesPage>("/api/files?" + query.ToQueryString(limit, offset), ct);

    /// <summary>How many files each month of this list holds, newest first. Empty when the list is not in date order.</summary>
    public async Task<Timeline> GetTimelineAsync(FileQuery query, CancellationToken ct = default) =>
        new((await GetAsync<MonthCounts>("/api/files?months=true&" + query.ToQueryString(0, 0), ct)).Months);

    private sealed class MonthCounts
    {
        [System.Text.Json.Serialization.JsonPropertyName("months")] public List<int[]> Months { get; set; } = [];
    }

    /// <summary>Semantic search, kept inside the same filters the library view uses.</summary>
    public async Task<List<FileItem>> SearchAsync(IEnumerable<string> texts, FileQuery query, int limit, int offset, CancellationToken ct = default) =>
        (await SearchWithChipsAsync(texts, query, limit, offset, ct)).Files;

    /// <summary>The same, and what the engine understood in the words (dates, colours, sizes...).</summary>
    public Task<SearchResult> SearchWithChipsAsync(IEnumerable<string> texts, FileQuery query, int limit, int offset, CancellationToken ct = default) =>
        PostAsync<SearchResult>("/api/search", query.ToSearchBody(texts, limit, offset), ct);

    /// <summary>The same, but right after the start, while the search model is still loading, <paramref name="early"/> gets what
    /// names, dates and colours alone can say. The full answer is returned as always.</summary>
    public async Task<SearchResult> SearchWithChipsAsync(IEnumerable<string> texts, FileQuery query, int limit, Action<SearchResult> early, CancellationToken ct = default)
    {
        var body = query.ToSearchBody(texts, limit, 0);
        body["first"] = true;
        var found = await PostAsync<SearchResult>("/api/search", body, ct);
        if (!found.Waiting) return found;
        ct.ThrowIfCancellationRequested();
        early(found);
        body.Remove("first");
        return await PostAsync<SearchResult>("/api/search", body, ct);
    }

    /// <summary>Reads a typed or spoken question into filters and the words left to search for.</summary>
    public Task<Understood> UnderstandAsync(string text, CancellationToken ct = default) =>
        PostAsync<Understood>("/api/understand", FileQuery.AskContext(text), ct);

    /// <summary>Files like this one. With <paramref name="words"/> the engine mixes the file's vector with the words
    /// ("like this, but at night"); <paramref name="textWeight"/> (0 to 1, engine default 0.5) says how much the words count.</summary>
    public async Task<List<FileItem>> SimilarAsync(int id, FileQuery query, int limit = 100, string? words = null, double? textWeight = null, bool stacks = true, CancellationToken ct = default)
    {
        var body = query.ToSearchBody([], limit, 0);
        body.Remove("qs");
        if (!stacks) body.Remove("stacks");
        body["similar_to"] = id;
        if (!string.IsNullOrWhiteSpace(words)) { body["text"] = words; if (textWeight is { } w) body["text_weight"] = w; }
        return (await PostAsync<SearchResult>("/api/search", body, ct)).Files;
    }

    public async Task<List<int>> GetFileIdsAsync(FileQuery query, CancellationToken ct = default) =>
        (await GetAsync<IdsResponse>("/api/files?ids_only=true&" + query.ToQueryString(100000, 0), ct)).Ids;

    public async Task<List<NameGroup>> GetNameGroupsAsync(CancellationToken ct = default) =>
        (await GetAsync<NameGroupsResponse>("/api/name_groups", ct)).Groups;

    public Task<TranscriptState> GetTranscriptAsync(int id, CancellationToken ct = default) => GetAsync<TranscriptState>($"/api/transcript/{id}", ct);
    public Task<TranscriptState> StartTranscriptAsync(int id, CancellationToken ct = default) => PostAsync<TranscriptState>($"/api/transcript/{id}", null, ct);

    /// <summary>Makes the preview video of a sequence (the first time only) so it can be played.</summary>
    public Uri MovUri(int id) => new(baseUri, $"/api/mov/{id}/preview.mp4{TokenQuery('?')}");
    /// <summary>Makes the playable copy of a .mov (or a numbered sequence) if there is none yet, and says where it is on this PC.</summary>
    public async Task<string?> PrepareMovAsync(int id, CancellationToken ct = default) => (await PostAsync<PreparedMedia>($"/api/mov/{id}/preview", null, ct)).Path;
    public async Task<string?> PrepareSequenceAsync(int id, CancellationToken ct = default) => (await PostAsync<PreparedMedia>($"/api/sequence/{id}/proxy", null, ct)).Path;
    public Task SetSequenceFpsAsync(int id, double fps, CancellationToken ct = default) => PostAsync<JsonElement>($"/api/sequence/{id}/fps", new { fps }, ct);
    public Task<LabelList> GetLabelsAsync(CancellationToken ct = default) => GetAsync<LabelList>("/api/labels", ct);
    /// <summary>Gives files a colour label, or clears it with null.</summary>
    public Task<LabelList> SetLabelAsync(IEnumerable<int> ids, string? label, CancellationToken ct = default) =>
        DoAsync<LabelList>("/api/labels", new { ids = ids.ToArray(), label }, ct);
    /// <summary>Hides pictures and clips below this size (0 = show all). Nothing is deleted.</summary>
    public async Task SetMinSideAsync(int pixels, string mode)
    {
        try { using var r = await _http.PostAsJsonAsync("/api/prefs", new { min_side = pixels, min_side_mode = mode }); } catch (Exception) { }
    }
    /// <summary>Remembers that this file was looked at just now, so "the one I had open an hour ago" finds it.</summary>
    public async Task NoteOpenedAsync(int id) { try { await PostAsync<JsonElement>($"/api/opened/{id}", null, default); } catch (Exception) { /* only a hint for searching */ } }
    /// <summary>Whether the files Windows lists as recently opened help the search. The list stays on this PC.</summary>
    public Task UseWindowsRecentAsync(bool on, CancellationToken ct = default) => PostAsync<JsonElement>("/api/prefs", new { windows_recent = on }, ct);
    /// <summary>Tags written into JPEG and PNG files, for other programs to find.</summary>
    public Task<TagsInFiles> GetTagsInFilesAsync(CancellationToken ct = default) => GetAsync<TagsInFiles>("/api/tags/in-files", ct);
    public Task<TagsInFiles> SetTagsInFilesAsync(bool on, CancellationToken ct = default) => PostAsync<TagsInFiles>("/api/tags/in-files", new { on }, ct);
    public Task<LeftOut> GetLeftOutAsync(CancellationToken ct = default) => GetAsync<LeftOut>("/api/leftout", ct);
    /// <summary>Leave a folder out (true), keep one inside a left-out folder in (false), or forget what was said about it (null). Nothing on disk changes.</summary>
    public Task<LeftOut> LeaveOutAsync(string path, bool? leave, CancellationToken ct = default) => PostAsync<LeftOut>("/api/leftout", new Dictionary<string, object?> { ["path"] = path, ["out"] = leave }, ct);
    public Task<HideRules> GetHideRulesAsync(CancellationToken ct = default) => GetAsync<HideRules>("/api/prefs", ct);
    /// <summary>Changes what the gallery hides. Only what is given changes; nothing is ever deleted.</summary>
    public Task SetHideRulesAsync(bool? textures = null, IEnumerable<string>? types = null, bool? showHidden = null, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>();
        if (textures is { } t) body["textures"] = t;
        if (types is not null) body["types"] = types.ToArray();
        if (showHidden is { } s) body["show_hidden"] = s;
        return PostAsync<JsonElement>("/api/prefs", body, ct);
    }
    /// <summary>Renames a found project ("" gives it its own name back) or stops showing it.</summary>
    public Task SetFoundProjectAsync(string key, string? name = null, bool? hidden = null, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?> { ["key"] = key };
        if (name is not null) body["name"] = name;
        if (hidden is { } h) body["hidden"] = h;
        return PostAsync<JsonElement>("/api/discover/project", body, ct);
    }
    public Task<TagList> GetTagsAsync(CancellationToken ct = default) => GetAsync<TagList>("/api/tags", ct);
    /// <summary>quiet: it can be taken back like anything else, but nobody has to be told.</summary>
    public Task<TagList> TagFilesAsync(IEnumerable<int> ids, IEnumerable<string>? add, IEnumerable<string>? remove, bool quiet = false, CancellationToken ct = default)
    {
        var body = new { ids = ids.ToList(), add = add?.ToList() ?? [], remove = remove?.ToList() ?? [] };
        return quiet ? PostAsync<TagList>("/api/tags", body, ct) : DoAsync<TagList>("/api/tags", body, ct);
    }
    /// <summary>Counts for the Refine options: over a browsed scope (kind, root, source, ...) or the given result ids.</summary>
    public Task<FacetResult> GetFacetsAsync(Dictionary<string, object?> scope, IEnumerable<int>? ids, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>(scope);
        if (ids is not null) body["ids"] = ids.ToList();
        return PostAsync<FacetResult>("/api/facets", body, ct);
    }


    /// <summary>Tells the engine how hard to work while indexing: quiet, balanced or fast.</summary>
    public async Task SetIndexSpeedAsync(string level)
    {
        try { using var r = await _http.PostAsJsonAsync("/api/index/speed", new { level }); } catch (Exception) { }
    }

    /// <summary>Find files that look or sound like a picture on disk.</summary>
    public async Task<List<FileItem>> SearchByImageAsync(string path, FileQuery query, string? words = null, double? textWeight = null, CancellationToken ct = default)
    {
        using var form = new MultipartFormDataContent();
        var bytes = new ByteArrayContent(await File.ReadAllBytesAsync(path, ct));
        form.Add(bytes, "file", Path.GetFileName(path));
        using var response = await _http.PostAsync("/api/search/image?limit=200" + (query.DirectoryPath is { } pathFilter ? "&directory=" + Uri.EscapeDataString(pathFilter) : "")
            + (query.Root is { } r ? $"&root={r}" : "")
            + (string.IsNullOrWhiteSpace(words) ? "" : "&text=" + Uri.EscapeDataString(words) + (textWeight is { } w ? "&text_weight=" + w.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")), form, ct);
        return (await ReadAsync<SearchResult>(response, ct)).Files;
    }


    public Task<List<ColorSwatch>> GetColorsAsync(CancellationToken ct = default) => GetAsync<List<ColorSwatch>>("/api/colors", ct);
    public async Task<List<SourceEntry>> GetSourcesAsync(CancellationToken ct = default) => (await GetAsync<SourcesResponse>("/api/sources", ct)).Sources;
    /// <summary>Source counts over what is on screen only, so the list follows the view.</summary>
    public async Task<List<SourceEntry>> GetSourcesAsync(Dictionary<string, object?> scope, CancellationToken ct = default) =>
        (await PostAsync<SourcesResponse>("/api/sources", scope, ct)).Sources;
    public Task<List<MoodEntry>> GetMoodsAsync(CancellationToken ct = default) => GetAsync<List<MoodEntry>>("/api/moods", ct);
    public Task<List<ProjectEntry>> GetProjectsAsync(CancellationToken ct = default) => GetAsync<List<ProjectEntry>>("/api/projects", ct);
    public Task<FileDetails> GetInfoAsync(int id, CancellationToken ct = default) => GetAsync<FileDetails>($"/api/info/{id}", ct);
    public async Task<List<IdeaEntry>> GetIdeasAsync(int n = 36, CancellationToken ct = default) => (await GetAsync<IdeasResponse>($"/api/ideas?n={n}", ct)).Ideas;
    public Task<WaveData> GetWaveAsync(int id, CancellationToken ct = default) => GetAsync<WaveData>($"/api/wave/{id}", ct);
    public async Task<List<(int Id, string Path)>> GetOcrPendingAsync(string mode, int limit, CancellationToken ct = default) =>
        (await GetAsync<OcrPending>($"/api/ocr/pending?limit={limit}&mode={Uri.EscapeDataString(mode)}", ct)).Files.Select(f => (f.Id, f.Path)).ToList();
    public Task StoreOcrAsync(IEnumerable<(int Id, string Text)> read, CancellationToken ct = default) =>
        PostAsync<JsonElement>("/api/ocr", new { read = read.Select(r => new { id = r.Id, text = r.Text }) }, ct);
    /// <summary>Moments inside videos and sounds that match these words (only those already analysed).</summary>
    public async Task<List<MomentHit>> SearchMomentsAsync(string text, int limit = 12, CancellationToken ct = default) =>
        (await PostAsync<MomentHits>("/api/moments/search", new { q = text, limit }, ct)).Moments;
    public Task<MomentQueue> QueueMomentsAsync(bool all, IEnumerable<int>? ids = null, CancellationToken ct = default) =>
        PostAsync<MomentQueue>("/api/moments/queue", new { all, ids = ids?.ToArray() ?? [] }, ct);
    public Task<MomentQueue> GetMomentQueueAsync(CancellationToken ct = default) => GetAsync<MomentQueue>("/api/moments/queue", ct);
    public Uri MomentFrameUri(int id, double seconds) => new(baseUri, $"/api/moments/{id}/frame?t={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}{TokenQuery('&')}");
    public Task<MomentState> GetMomentsAsync(int id, CancellationToken ct = default) => GetAsync<MomentState>($"/api/moments/{id}", ct);
    public Task<MomentState> StartMomentsAsync(int id, CancellationToken ct = default) => PostAsync<MomentState>($"/api/moments/{id}", null, ct);
    public async Task SetProposedNameAsync(int id, string name, CancellationToken ct = default)
    {
        using var response = await _http.PutAsJsonAsync("/api/names", new { file_ids = new[] { id }, new_name = name }, ct);
        if (!response.IsSuccessStatusCode) throw new EngineException(await ReadErrorAsync(response), (int)response.StatusCode);
    }
    public Task<DiscoverResponse> GetDiscoverAsync(CancellationToken ct = default) => GetAsync<DiscoverResponse>("/api/discover", ct);
    /// <summary>The last duplicate scan (instant). <paramref name="rescan"/> compares the library again.</summary>
    /// <param name="every">All the sets instead of the first ones; read away from the window's thread, it is a lot of text.</param>
    public Task<DuplicatesResponse> GetDuplicatesAsync(bool rescan = false, bool cachedOnly = false, bool every = false, CancellationToken ct = default)
    {
        var url = "/api/duplicates?" + (rescan ? "rescan=true" : cachedOnly ? "cached_only=true" : "") + (every ? "&every=true" : "");
        return every ? Task.Run(() => GetAsync<DuplicatesResponse>(url, ct), ct) : GetAsync<DuplicatesResponse>(url, ct);
    }

    /// <summary>Returns its number. person: the pictures of someone.</summary>
    public async Task<int> CreateProjectAsync(string name, IEnumerable<int> fileIds, bool person = false, CancellationToken ct = default) =>
        (await DoAsync<JsonElement>("/api/projects", new { name, file_ids = fileIds.ToArray(), person }, ct)).GetProperty("id").GetInt32();
    /// <summary>The engine's proposals for new spaces ("Auto-group"). Nothing is created until the caller keeps one.</summary>
    public Task<ClusterResponse> ProposeSpacesAsync(bool unassignedOnly = true, CancellationToken ct = default) =>
        PostAsync<ClusterResponse>("/api/cluster", new { unassigned = unassignedOnly }, ct);
    /// <summary>Which files fit these short descriptions ("cats", "dogs at the beach"). Read only.</summary>
    public Task<SpaceMatchResult> MatchSpacesAsync(IEnumerable<string> descriptions, CancellationToken ct = default) =>
        PostAsync<SpaceMatchResult>("/api/spaces/match", new { descriptions = descriptions.ToArray() }, ct);
    /// <summary>Returns how many were not in it yet.</summary>
    public async Task<int> AddToProjectAsync(int project, IEnumerable<int> fileIds, CancellationToken ct = default) =>
        (await DoAsync<JsonElement>($"/api/projects/{project}/add", new { file_ids = fileIds.ToArray() }, ct)).TryGetProperty("added", out var n) ? n.GetInt32() : 0;
    /// <summary>Files that probably belong in a space (nearest to what it holds, not members, not dismissed). Nothing is added.</summary>
    public async Task<List<FileItem>> GetSpaceSuggestionsAsync(int project, int limit = 12, CancellationToken ct = default) =>
        (await GetAsync<SearchResult>($"/api/projects/{project}/suggestions?limit={limit}{(FileQuery.Stacks ? "&stacks=true" : "")}", ct)).Files;
    /// <summary>"Not this one": the files are not offered for this space again.</summary>
    public Task DismissSuggestionsAsync(int project, IEnumerable<int> fileIds, CancellationToken ct = default) =>
        PostAsync<JsonElement>($"/api/projects/{project}/suggestions/dismiss", new { file_ids = fileIds.ToArray() }, ct);
    public Task RemoveFromProjectAsync(int project, IEnumerable<int> fileIds, CancellationToken ct = default) =>
        DoAsync<JsonElement>($"/api/projects/{project}/remove", new { file_ids = fileIds.ToArray() }, ct);

    /// <summary>Moves files to the Recycle Bin and says which ones went. Many go in steps, and come back as one.</summary>
    public async Task<Reconciled> DeleteFilesAsync(IEnumerable<int> fileIds, CancellationToken ct = default)
    {
        var went = new Reconciled { Since = -1 };
        var group = Guid.NewGuid().ToString("N");
        try
        {
            foreach (var chunk in fileIds.Distinct().Chunk(500))
            {
                var r = await PostAsync<Reconciled>("/api/file_actions", new { action = "delete", file_ids = chunk, group }, ct);
                if (went.Since < 0) went.Since = r.Since;
                went.Epoch = r.Epoch; went.Ids.AddRange(r.Ids);
            }
            return went;
        }
        finally { Undoable?.Invoke(); }                  // also when only some of them went
    }

    /// <summary>"copy" or "move" on indexed originals. The engine never overwrites.</summary>
    public Task FileActionAsync(string action, IEnumerable<int> fileIds, string? destination = null, CancellationToken ct = default) =>
        DoAsync<JsonElement>("/api/file_actions", new { action, file_ids = fileIds.ToArray(), destination }, ct);

    /// <summary>Queues one export per file. The engine writes new files and never touches the originals.</summary>
    public async Task<List<ExportJob>> StartExportAsync(IEnumerable<int> fileIds, ExportSpec spec, string? destination, CancellationToken ct = default) =>
        (await PostAsync<ExportJobs>("/api/export", spec.ToBody(fileIds, destination), ct)).Jobs;
    public async Task<List<ExportJob>> GetExportJobsAsync(CancellationToken ct = default) => (await GetAsync<ExportJobs>("/api/export/jobs", ct)).Jobs;
    public Task CancelExportAsync(int id, CancellationToken ct = default) => PostAsync<JsonElement>($"/api/export/jobs/{id}/cancel", null, ct);
    /// <summary>Forgets the finished, failed and cancelled exports.</summary>
    public Task ClearExportsAsync(CancellationToken ct = default) => PostAsync<JsonElement>("/api/export/clear", null, ct);

    private async Task<T> GetAsync<T>(string url, CancellationToken ct)
    {
        using var response = await _http.GetAsync(url, ct);
        return await ReadAsync<T>(response, ct);
    }

    /// <summary>Something was done to files that can be taken back: <see cref="LatestUndoAsync"/> says what.</summary>
    public event Action? Undoable;
    public Task<UndoStep> LatestUndoAsync(CancellationToken ct = default) => GetAsync<UndoStep>("/api/undo", ct);
    /// <summary>Takes back the latest thing, or this one. Id 0: there was nothing to take back.</summary>
    public Task<UndoStep> UndoAsync(int? id = null, CancellationToken ct = default) => PostAsync<UndoStep>("/api/undo", new { id }, ct);

    private async Task<T> DoAsync<T>(string url, object body, CancellationToken ct)
    {
        var r = await PostAsync<T>(url, body, ct);
        Undoable?.Invoke();
        return r;
    }

    private async Task<T> PostAsync<T>(string url, object? body, CancellationToken ct)
    {
        using HttpContent content = body is null ? new StringContent("") : JsonContent.Create(body);
        using var response = await _http.PostAsync(url, content, ct);
        return await ReadAsync<T>(response, ct);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode) throw new EngineException(await ReadErrorAsync(response), (int)response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct))!;
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String) return d.GetString()!;
        }
        catch { }
        return $"Request failed ({(int)response.StatusCode})";
    }

    public void Dispose() => _http.Dispose();
}
