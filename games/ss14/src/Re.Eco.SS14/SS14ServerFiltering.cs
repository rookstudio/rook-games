namespace Re.Eco.SS14;

/// <summary>The one filter/sort implementation shared by the hub, favorites and history surfaces.</summary>
public static class SS14ServerFiltering
{
    /// <summary>Applies a filter and sort; never mutates the input.</summary>
    public static IReadOnlyList<SS14ServerView> Apply(
        IEnumerable<SS14ServerView> servers,
        SS14ServerFilter? filter)
    {
        ArgumentNullException.ThrowIfNull(servers);
        filter ??= new SS14ServerFilter();
        var query = servers.Where(server => Matches(server, filter));
        query = (filter.Sort ?? "players").Trim().ToLowerInvariant() switch
        {
            "name" => query
                .OrderBy(server => server.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(server => server.Address, StringComparer.OrdinalIgnoreCase),
            "address" => query.OrderBy(server => server.Address, StringComparer.OrdinalIgnoreCase),
            _ => query
                .OrderByDescending(server => server.Players)
                .ThenBy(server => server.Name, StringComparer.OrdinalIgnoreCase),
        };
        if (filter.Limit is { } limit)
        {
            if (limit < 0)
                throw new SS14Exception("ss14.filter-limit", "--limit cannot be negative.");
            query = query.Take(limit);
        }
        return query.ToArray();
    }

    private static bool Matches(SS14ServerView server, SS14ServerFilter filter)
    {
        if (filter.FavoritesOnly && !server.Favorite)
            return false;
        if (filter.HistoryOnly && !server.InHistory)
            return false;
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var search = filter.Search.Trim();
            if (!Contains(server.Name, search)
                && !Contains(server.Description, search)
                && !Contains(server.Address, search)
                && !server.Tags.Any(tag => Contains(tag, search)))
            {
                return false;
            }
        }
        if (!string.IsNullOrWhiteSpace(filter.Tag)
            && !SS14Tags.Has(server.Tags, filter.Tag.Trim()))
            return false;
        if (!string.IsNullOrWhiteSpace(filter.Region)
            && !Same(server.Region, filter.Region))
            return false;
        if (!string.IsNullOrWhiteSpace(filter.Language)
            && !Same(server.Language, filter.Language))
            return false;
        if (!string.IsNullOrWhiteSpace(filter.RolePlay)
            && !Same(server.RolePlay, filter.RolePlay))
            return false;
        if (filter.MinimumPlayers is { } minimum && server.Players < minimum)
            return false;
        return true;
    }

    private static bool Contains(string? value, string search) =>
        value?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;

    private static bool Same(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);
}
