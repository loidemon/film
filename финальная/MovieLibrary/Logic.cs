namespace MovieLibrary;

public record Movie(long Id, string Title, int Year, int Minutes, string Genres, int Rating = 0)
{
    public string[] GenreNames => Genres.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

public record Filter(IReadOnlyCollection<string> Genres, int? FromYear, int? ToYear, int? FromMinutes, int? ToMinutes)
{
    public static Filter Empty => new(Array.Empty<string>(), null, null, null, null);
}

public static class Rules
{
    public static bool Matches(Movie m, Filter filter) =>
        (!filter.Genres.Any() || filter.Genres.All(selected => m.GenreNames.Contains(selected, StringComparer.OrdinalIgnoreCase))) &&
        (!filter.FromYear.HasValue || m.Year >= filter.FromYear) &&
        (!filter.ToYear.HasValue || m.Year <= filter.ToYear) &&
        (!filter.FromMinutes.HasValue || m.Minutes >= filter.FromMinutes) &&
        (!filter.ToMinutes.HasValue || m.Minutes <= filter.ToMinutes);

    public static List<(Movie Movie, int Score)> Recommend(IEnumerable<Movie> all, int limit = 20)
    {
        var movies = all.ToList();
        var weights = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in movies.Where(m => m.Rating != 0))
            foreach (var g in m.GenreNames)
                weights[g] = weights.GetValueOrDefault(g) + m.Rating;
        return movies.Where(m => m.Rating == 0)
            .Select(m => (Movie: m, Score: m.GenreNames.Sum(g => weights.GetValueOrDefault(g))))
            .OrderByDescending(x => x.Score).ThenBy(x => x.Movie.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit).ToList();
    }

    // Returns a random candidate. When a different film is available, a repeat click
    // must not return the same film as the immediately preceding spin.
    public static Movie PickNext(IReadOnlyList<Movie> candidates, long? previousId = null, Random? random = null)
    {
        if (candidates.Count == 0) throw new ArgumentException("Нет фильмов для выбора.", nameof(candidates));
        random ??= Random.Shared;
        if (candidates.Count == 1) return candidates[0];
        var choices = previousId is null ? candidates.ToArray() : candidates.Where(m => m.Id != previousId).ToArray();
        if (choices.Length == 0) choices = candidates.ToArray();
        return choices[random.Next(choices.Length)];
    }

    // Automatically constrain entered years to the years actually present in the catalog.
    public static int ClampYear(int year, IEnumerable<Movie> movies)
    {
        var years = movies.Select(m => m.Year).ToList();
        return years.Count == 0 ? year : Math.Clamp(year, years.Min(), years.Max());
    }

    public static void ValidateFilter(Filter f)
    {
        if (f.FromMinutes is < 1 or > 10000 || f.ToMinutes is < 1 or > 10000)
            throw new ArgumentException("Длительность должна быть от 1 до 10000 минут.");
        if (f.FromYear > f.ToYear || f.FromMinutes > f.ToMinutes)
            throw new ArgumentException("Нижняя граница не может превышать верхнюю.");
    }
}
