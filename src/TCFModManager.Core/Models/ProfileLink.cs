namespace TCFModManager.Core.Models;

// OPEN-92 D1: an SPT profile on this install that plays with one mod list.
public sealed record ProfileLink(string ProfileId, Guid ListId, DateTimeOffset? LastPlayedAt = null);
