using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace MovieLibrary;

public sealed class Database
{
    public const string DataUrl = "https://raw.githubusercontent.com/peetck/IMDB-Top1000-Movies/master/IMDB-Movie-Data.csv";
    public string FilePath { get; }
    private readonly string _connectionString;

    public Database(string filePath)
    {
        FilePath = filePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = filePath }.ToString();
        Initialize();
    }
    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connectionString);
        db.Open();
        using var pragma = db.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON;";
        pragma.ExecuteNonQuery();
        return db;
    }
    private void Initialize()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS users(
              id INTEGER PRIMARY KEY, login TEXT NOT NULL COLLATE NOCASE UNIQUE,
              password_hash TEXT NOT NULL, created_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS movies(
              id INTEGER PRIMARY KEY, title TEXT NOT NULL,
              release_year INTEGER NOT NULL, runtime_minutes INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS genres(
              id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE);
            CREATE TABLE IF NOT EXISTS movie_genres(
              movie_id INTEGER NOT NULL REFERENCES movies(id),
              genre_id INTEGER NOT NULL REFERENCES genres(id),
              PRIMARY KEY(movie_id, genre_id));
            CREATE TABLE IF NOT EXISTS ratings(
              user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
              movie_id INTEGER NOT NULL REFERENCES movies(id),
              value INTEGER NOT NULL CHECK(value IN(-1,1)),
              PRIMARY KEY(user_id, movie_id));
            CREATE INDEX IF NOT EXISTS idx_movies_year ON movies(release_year);
            CREATE INDEX IF NOT EXISTS idx_movie_genres_genre ON movie_genres(genre_id);
            """;
        cmd.ExecuteNonQuery();
    }
    // Import rows from the supplied Microsoft Access database on Windows.
    // Requires Microsoft Access Database Engine (ACE) with matching process architecture.
    public int ImportAccess(string accessPath)
    {
        var cs = $"Provider=Microsoft.ACE.OLEDB.12.0;Data Source={accessPath};Persist Security Info=False;";
        using var access = new System.Data.OleDb.OleDbConnection(cs);
        access.Open();
        using var cmd = new System.Data.OleDb.OleDbCommand("SELECT [Title], [Genres], [ReleaseYear], [RuntimeMinutes] FROM [movies] ORDER BY [MovieID]", access);
        using var reader = cmd.ExecuteReader() ?? throw new InvalidDataException("Таблица movies пуста.");
        var rows = new List<string[]> { new[] { "Title", "Genre", "Year", "Runtime (Minutes)" } };
        while (reader.Read())
        {
            rows.Add(new[] {
                Convert.ToString(reader[0], CultureInfo.InvariantCulture) ?? "",
                Convert.ToString(reader[1], CultureInfo.InvariantCulture) ?? "",
                Convert.ToString(reader[2], CultureInfo.InvariantCulture) ?? "",
                Convert.ToString(reader[3], CultureInfo.InvariantCulture) ?? ""
            });
        }
        if (rows.Count < 2) throw new InvalidDataException("В таблице movies нет фильмов.");
        string escape(string field) => "\"" + field.Replace("\"", "\"\"") + "\"";
        var temporaryCsv = Path.Combine(Path.GetTempPath(), "movies_import_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            File.WriteAllLines(temporaryCsv, rows.Select(row => string.Join(",", row.Select(escape))), new UTF8Encoding(false));
            return ImportCsv(temporaryCsv);
        }
        finally { if (File.Exists(temporaryCsv)) File.Delete(temporaryCsv); }
    }

    public int MovieCount()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM movies";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
    public long Register(string login, string password, string confirmation)
    {
        if (login != login.Trim() || login.Length < 3 || login.Length > 30 || string.IsNullOrWhiteSpace(login))
            throw new ArgumentException("Логин: от 3 до 30 символов, без пробелов по краям.");
        if (password.Length < 8) throw new ArgumentException("Пароль должен содержать минимум 8 символов.");
        if (password != confirmation) throw new ArgumentException("Пароли не совпадают.");
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 120_000, HashAlgorithmName.SHA256, 32);
        var stored = $"pbkdf2_sha256$120000${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO users(login,password_hash,created_at) VALUES($login,$hash,$created); SELECT last_insert_rowid()";
        cmd.Parameters.AddWithValue("$login", login);
        cmd.Parameters.AddWithValue("$hash", stored);
        cmd.Parameters.AddWithValue("$created", DateTime.UtcNow.ToString("O"));
        try { return (long)(cmd.ExecuteScalar() ?? 0L); }
        catch (SqliteException e) when (e.SqliteErrorCode == 19)
        { throw new ArgumentException("Такой логин уже занят."); }
    }
    public long? Login(string login, string password)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, password_hash FROM users WHERE login=$login";
        cmd.Parameters.AddWithValue("$login", login);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        var id = reader.GetInt64(0);
        var parts = reader.GetString(1).Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2_sha256" || !int.TryParse(parts[1], out var iterations)) return null;
        var salt = Convert.FromBase64String(parts[2]);
        var expected = Convert.FromBase64String(parts[3]);
        var supplied = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(expected, supplied) ? id : null;
    }
    public List<string> GetGenres()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT name FROM genres ORDER BY name";
        using var rd = cmd.ExecuteReader();
        var genres = new List<string>();
        while (rd.Read()) genres.Add(rd.GetString(0));
        return genres;
    }
    public List<Movie> GetMovies(long userId)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT m.id, m.title, m.release_year, m.runtime_minutes,
                COALESCE(group_concat(g.name, ', '), ''), COALESCE(r.value, 0)
            FROM movies m
            LEFT JOIN movie_genres mg ON mg.movie_id=m.id
            LEFT JOIN genres g ON g.id=mg.genre_id
            LEFT JOIN ratings r ON r.movie_id=m.id AND r.user_id=$userId
            GROUP BY m.id, m.title, m.release_year, m.runtime_minutes, r.value
            ORDER BY m.title COLLATE NOCASE
            """;
        cmd.Parameters.AddWithValue("$userId", userId);
        using var rd = cmd.ExecuteReader();
        var results = new List<Movie>();
        while (rd.Read()) results.Add(new(rd.GetInt64(0), rd.GetString(1), rd.GetInt32(2), rd.GetInt32(3), rd.GetString(4), rd.GetInt32(5)));
        return results;
    }
    public void Rate(long userId, long movieId, int clicked)
    {
        if (clicked != 1 && clicked != -1) throw new ArgumentException("Недопустимая оценка.");
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var get = db.CreateCommand();
        get.Transaction = tx;
        get.CommandText = "SELECT value FROM ratings WHERE user_id=$u AND movie_id=$m";
        get.Parameters.AddWithValue("$u", userId);
        get.Parameters.AddWithValue("$m", movieId);
        var old = get.ExecuteScalar();
        using var save = db.CreateCommand();
        save.Transaction = tx;
        save.Parameters.AddWithValue("$u", userId);
        save.Parameters.AddWithValue("$m", movieId);
        if (old is not null && Convert.ToInt32(old) == clicked)
        {
            save.CommandText = "DELETE FROM ratings WHERE user_id=$u AND movie_id=$m";
        }
        else
        {
            save.CommandText = "INSERT INTO ratings(user_id,movie_id,value) VALUES($u,$m,$v) ON CONFLICT(user_id,movie_id) DO UPDATE SET value=excluded.value";
            save.Parameters.AddWithValue("$v", clicked);
        }
        save.ExecuteNonQuery();
        tx.Commit();
    }

    // CSV imported in a single transaction. Supports Title,Genre,Year,Runtime (Minutes).
    public int ImportCsv(string path)
    {
        var rows = Csv.Read(System.IO.File.ReadAllText(path, Encoding.UTF8)).ToList();
        if (rows.Count < 2) throw new InvalidDataException("CSV пуст или не содержит строк с фильмами.");
        var header = rows[0].Select(s => s.Trim('\uFEFF', ' ')).ToArray();
        int column(string name) => Array.FindIndex(header, h => string.Equals(h, name, StringComparison.OrdinalIgnoreCase));
        int titleI = column("Title"), genreI = column("Genre"), yearI = column("Year"), minutesI = column("Runtime (Minutes)");
        if (titleI < 0 || genreI < 0 || yearI < 0 || minutesI < 0)
            throw new InvalidDataException("В CSV нужны столбцы Title, Genre, Year, Runtime (Minutes).");
        var prepared = new List<(string Title, int Year, int Minutes, string[] Genres)>();
        foreach (var row in rows.Skip(1))
        {
            if (row.Length <= new[] { titleI, genreI, yearI, minutesI }.Max())
                throw new InvalidDataException("Обнаружена неполная строка CSV.");
            var title = row[titleI].Trim();
            var genres = row[genreI].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (string.IsNullOrEmpty(title) || genres.Length == 0 ||
                !int.TryParse(row[yearI], out var year) || year < 1888 || year > 3000 ||
                !int.TryParse(row[minutesI], out var minutes) || minutes <= 0)
                throw new InvalidDataException($"Некорректная запись CSV: {title}.");
            prepared.Add((title, year, minutes, genres));
        }
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var clear = db.CreateCommand();
        clear.Transaction = tx;
        clear.CommandText = "SELECT COUNT(*) FROM movies";
        if ((long)(clear.ExecuteScalar() ?? 0L) != 0)
            throw new InvalidOperationException("Каталог уже заполнен. Повторный импорт запрещён.");
        using var addMovie = db.CreateCommand();
        addMovie.Transaction = tx;
        addMovie.CommandText = "INSERT INTO movies(title,release_year,runtime_minutes) VALUES($t,$y,$r); SELECT last_insert_rowid()";
        var pTitle = addMovie.Parameters.Add("$t", SqliteType.Text);
        var pYear = addMovie.Parameters.Add("$y", SqliteType.Integer);
        var pRuntime = addMovie.Parameters.Add("$r", SqliteType.Integer);
        using var genreInsert = db.CreateCommand();
        genreInsert.Transaction = tx;
        genreInsert.CommandText = "INSERT OR IGNORE INTO genres(name) VALUES($g); SELECT id FROM genres WHERE name=$g";
        var pGenre = genreInsert.Parameters.Add("$g", SqliteType.Text);
        using var link = db.CreateCommand();
        link.Transaction = tx;
        link.CommandText = "INSERT OR IGNORE INTO movie_genres(movie_id,genre_id) VALUES($m,$g)";
        var pMovieId = link.Parameters.Add("$m", SqliteType.Integer);
        var pGenreId = link.Parameters.Add("$g", SqliteType.Integer);
        foreach (var movie in prepared)
        {
            pTitle.Value = movie.Title; pYear.Value = movie.Year; pRuntime.Value = movie.Minutes;
            long movieId = (long)(addMovie.ExecuteScalar() ?? 0L);
            foreach (var genre in movie.Genres.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                pGenre.Value = genre;
                long genreId = (long)(genreInsert.ExecuteScalar() ?? 0L);
                pMovieId.Value = movieId; pGenreId.Value = genreId;
                link.ExecuteNonQuery();
            }
        }
        tx.Commit();
        return prepared.Count;
    }
    public async Task<int> DownloadAndImportAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MovieLibraryStudentProject/1.0");
        var csv = await http.GetStringAsync(DataUrl);
        var temp = Path.Combine(Path.GetTempPath(), "movielibrary_1000_" + Guid.NewGuid().ToString("N") + ".csv");
        try { await System.IO.File.WriteAllTextAsync(temp, csv, Encoding.UTF8); return ImportCsv(temp); }
        finally { if (System.IO.File.Exists(temp)) System.IO.File.Delete(temp); }
    }
}

public static class Csv
{
    public static IEnumerable<string[]> Read(string text)
    {
        var row = new List<string>();
        var item = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                if (quoted && i + 1 < text.Length && text[i + 1] == '"') { item.Append('"'); i++; }
                else quoted = !quoted;
            }
            else if (c == ',' && !quoted) { row.Add(item.ToString()); item.Clear(); }
            else if ((c == '\r' || c == '\n') && !quoted)
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(item.ToString()); item.Clear();
                if (row.Any(x => !string.IsNullOrWhiteSpace(x))) yield return row.ToArray();
                row.Clear();
            }
            else item.Append(c);
        }
        if (quoted) throw new InvalidDataException("Незакрытые кавычки в CSV.");
        row.Add(item.ToString());
        if (row.Any(x => !string.IsNullOrWhiteSpace(x))) yield return row.ToArray();
    }
}
