namespace TCFModManager.Core.Services;

//
// What a read of an sp-mod listing brought. sp-mod hands out saved copies of its list, and their
// headers don't always say how old they are, so how far a read reaches goes by the updates in it, by
// sp-mod's own clock. Newest is the latest of them. CompleteTo is the moment up to which nothing the
// read asked for is missing, or null when that can't be told.
//
public sealed record CatalogRead<T>(List<T> Listings, DateTimeOffset? CompleteTo, DateTimeOffset? Newest);
