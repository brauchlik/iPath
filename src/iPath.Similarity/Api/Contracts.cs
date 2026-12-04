namespace iPath.Similarity.Api;

public sealed record UpsertItem(Guid CaseId, string Kind, string Text);

public sealed record UpsertRequest(List<UpsertItem> Items);

public sealed record UpsertResponse(int Stored, int Unchanged);

// Text or CaseId+Kind is the query. Target is the kind to search in (default: the query's kind, Description for a text).
public sealed record SearchRequest(string? Text, Guid? CaseId, string? Kind, string? Target, int K);

// Ids, kind and score only; never content.
public sealed record SearchHitDto(Guid CaseId, string Kind, double Score);

public sealed record SearchResponse(List<SearchHitDto> Hits);

public sealed record StatusResponse(int Entries, string Model, int Dimension);

public sealed record EntryDto(Guid CaseId, string Kind);

// Ids and kinds only. Next is the cursor for the following page, null at the end.
public sealed record EntriesResponse(List<EntryDto> Items, long? Next);
