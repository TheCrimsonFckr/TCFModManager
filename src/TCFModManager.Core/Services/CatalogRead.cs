namespace TCFModManager.Core.Services;

//
// What a read of an sp-mod listing brought. CompleteTo is the moment, by sp-mod's clock, up to which
// nothing it was asked for is missing, or null when that can't be told. Age is how old the oldest page
// was when it arrived, or null when sp-mod didn't say.
//
public sealed record CatalogRead<T>(List<T> Listings, DateTimeOffset? CompleteTo, TimeSpan? Age);
