using System;
using System.Drawing;
using System.Windows.Forms;

namespace MovieLibrary;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        try
        {
            var dataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MovieLibraryStudent");
            Directory.CreateDirectory(dataFolder);
            var db = new Database(Path.Combine(dataFolder, "app.db"));
            if (db.MovieCount() == 0)
            {
                var accessFile = Path.Combine(AppContext.BaseDirectory, "Data", "movies.accdb");
                try
                {
                    if (File.Exists(accessFile)) db.ImportAccess(accessFile);
                    else throw new FileNotFoundException("Исходный Access-файл не найден.");
                }
                catch (Exception ex)
                {
                    var message = "Не удалось импортировать каталог из Access.\n\n" + ex.Message +
                        "\n\nМожно вручную экспортировать таблицу movies из Access в CSV и выбрать полученный файл.";
                    if (MessageBox.Show(message + "\n\nВыбрать CSV сейчас?", "Импорт фильмов", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    {
                        using var dlg = new OpenFileDialog { Filter = "CSV (*.csv)|*.csv" };
                        if (dlg.ShowDialog() == DialogResult.OK)
                            try { db.ImportCsv(dlg.FileName); }
                            catch (Exception error) { MessageBox.Show(error.Message, "Ошибка CSV"); }
                    }
                }
            }
            Application.Run(new AppForm(db));
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Ошибка приложения", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}

public sealed class AppForm : Form
{
    private readonly Database db;
    private long userId;
    private readonly Color ink = Color.FromArgb(29, 39, 57);
    private readonly Color accent = Color.FromArgb(70, 96, 205);
    private readonly Color pale = Color.FromArgb(243, 246, 252);
    private readonly Panel root = new() { Dock = DockStyle.Fill };
    private readonly FlowLayoutPanel nav = new() { Dock = DockStyle.Top, Height = 62, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(18, 12, 0, 0), BackColor = Color.White };
    private readonly Panel content = new() { Dock = DockStyle.Fill, Padding = new Padding(22), BackColor = Color.FromArgb(247, 249, 253) };
    private readonly CheckedListBox genreList = new() { CheckOnClick = true, Width = 205, Height = 215, BorderStyle = BorderStyle.FixedSingle };
    private readonly TextBox fromYear = new() { Width = 96, PlaceholderText = "От года" };
    private readonly TextBox toYear = new() { Width = 96, PlaceholderText = "До года" };
    private readonly TextBox fromMinutes = new() { Width = 96, PlaceholderText = "От минут" };
    private readonly TextBox toMinutes = new() { Width = 96, PlaceholderText = "До минут" };
    private Filter activeFilter = Filter.Empty;
    private DataGridView? grid;
    private List<Movie> allMovies = new();
    private Movie? selectedMovie;
    private string page = "";
    private Label? countLabel;
    private Label? movieCard;
    private Label? statusLabel;

    public AppForm(Database database)
    {
        db = database;
        Text = "Библиотека фильмов";
        MinimumSize = new Size(960, 680);
        Size = new Size(1190, 790);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10);
        ForeColor = ink;
        BackColor = pale;
        root.Controls.Add(content);
        root.Controls.Add(nav);
        Controls.Add(root);
        ShowLogin();
    }
    private Button Btn(string label, EventHandler click, int width = 145)
    {
        var b = new Button { Text = label, Width = width, Height = 38, FlatStyle = FlatStyle.Flat, BackColor = accent, ForeColor = Color.White, Margin = new Padding(4), Cursor = Cursors.Hand };
        b.FlatAppearance.BorderSize = 0;
        b.Click += click;
        return b;
    }
    // Compact rating buttons: labels are replaced by emoji while actions stay unchanged.
    private Button RatingButton(int value, EventHandler click)
    {
        var b = Btn(value == 1 ? "❤️" : "💔", click, 54);
        b.Height = 40;
        b.Font = new Font("Segoe UI Emoji", 15, FontStyle.Regular);
        b.AccessibleName = value == 1 ? "Нравится" : "Не нравится";
        b.BackColor = value == 1 ? Color.FromArgb(235, 87, 110) : Color.FromArgb(107, 121, 145);
        return b;
    }
    private Label L(string text, int size = 10, bool bold = false) => new() { Text = text, AutoSize = true, ForeColor = ink, Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular), Margin = new Padding(4, 8, 4, 8) };
    private FlowLayoutPanel Flow(int height = 50) => new() { Dock = DockStyle.Top, AutoSize = false, Height = height, WrapContents = true, FlowDirection = FlowDirection.LeftToRight };
    private void Clear(string section, bool showNav = true)
    {
        page = section;
        content.Controls.Clear(); nav.Controls.Clear(); nav.Visible = showNav;
        if (showNav)
        {
            foreach (var (name, action) in new (string, EventHandler)[] { ("Библиотека", (_, _) => ShowLibrary()), ("Рулетка", (_, _) => ShowRoulette()), ("Рекомендации", (_, _) => ShowRecommendations()), ("Справка", (_, _) => ShowHelp()), ("Выход", (_, _) => { userId = 0; activeFilter = Filter.Empty; ShowLogin(); }) })
            {
                var b = Btn(name, action, name == "Рекомендации" ? 165 : 140);
                b.BackColor = name == section ? accent : Color.FromArgb(100, 115, 145);
                nav.Controls.Add(b);
            }
        }
    }
    private void Error(Exception ex) => MessageBox.Show(ex.Message, "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    private void ShowLogin(bool register = false)
    {
        Clear("Вход", false);
        var panel = new TableLayoutPanel { Width = 440, Height = register ? 340 : 280, ColumnCount = 1, RowCount = 8, Padding = new Padding(22), BackColor = Color.White, Anchor = AnchorStyles.None };
        panel.Controls.Add(L(register ? "Регистрация" : "Вход в библиотеку", 20, true));
        var login = new TextBox { PlaceholderText = "Логин (3–30 символов)", Width = 370 };
        var password = new TextBox { PlaceholderText = "Пароль (от 8 символов)", UseSystemPasswordChar = true, Width = 370 };
        var confirm = new TextBox { PlaceholderText = "Повторите пароль", UseSystemPasswordChar = true, Width = 370 };
        panel.Controls.Add(login); panel.Controls.Add(password);
        if (register) panel.Controls.Add(confirm);
        panel.Controls.Add(Btn(register ? "Зарегистрироваться" : "Войти", (_, _) =>
        {
            try
            {
                if (register) { db.Register(login.Text, password.Text, confirm.Text); MessageBox.Show("Аккаунт создан. Теперь войдите."); ShowLogin(); }
                else
                {
                    var id = db.Login(login.Text, password.Text);
                    if (id is null) { MessageBox.Show("Неверный логин или пароль."); return; }
                    userId = id.Value; ShowLibrary();
                }
            }
            catch (Exception ex) { Error(ex); }
        }, 230));
        panel.Controls.Add(Btn(register ? "Назад ко входу" : "Создать аккаунт", (_, _) => ShowLogin(!register), 230));
        if (db.MovieCount() == 0) panel.Controls.Add(L("Каталог пуст. Проверьте импорт из Access.", 9));
        content.Controls.Add(panel);
        void center(object? s, EventArgs e) => panel.Location = new Point(Math.Max(0, (content.ClientSize.Width - panel.Width) / 2), Math.Max(0, (content.ClientSize.Height - panel.Height) / 2));
        content.Resize -= center; content.Resize += center; center(null, EventArgs.Empty);
    }
    private void LoadMovies() => allMovies = db.GetMovies(userId);
    private void ShowLibrary()
    {
        try { LoadMovies(); } catch (Exception ex) { Error(ex); return; }
        Clear("Библиотека");
        // Layout uses two true columns so filters never overlap the catalog.
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var sidebar = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12), BackColor = Color.White };
        var filterStack = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        filterStack.Controls.Add(L("Жанры", 10, true));
        genreList.Items.Clear();
        foreach (var genre in db.GetGenres()) genreList.Items.Add(genre, activeFilter.Genres.Contains(genre));
        filterStack.Controls.Add(genreList);
        filterStack.Controls.Add(L("Год выпуска", 10, true));
        var years = new FlowLayoutPanel { Width = 220, Height = 42, WrapContents = false, Margin = Padding.Empty };
        fromYear.Width = 98;
        toYear.Width = 98;
        years.Controls.Add(fromYear); years.Controls.Add(toYear);
        filterStack.Controls.Add(years);
        filterStack.Controls.Add(L("Длительность (мин)", 10, true));
        var minutes = new FlowLayoutPanel { Width = 220, Height = 42, WrapContents = false, Margin = Padding.Empty };
        fromMinutes.Width = 98;
        toMinutes.Width = 98;
        minutes.Controls.Add(fromMinutes); minutes.Controls.Add(toMinutes);
        filterStack.Controls.Add(minutes);
        RestoreFilterInputs();
        filterStack.Controls.Add(Btn("Применить", (_, _) =>
        {
            try
            {
                int? parse(TextBox t, string field)
                {
                    if (string.IsNullOrWhiteSpace(t.Text)) return null;
                    if (!int.TryParse(t.Text, out int value)) throw new ArgumentException($"Поле «{field}» должно содержать целое число.");
                    return value;
                }
                int? clampYear(int? value) => value.HasValue ? Rules.ClampYear(value.Value, allMovies) : null;
                var candidate = new Filter(
                    genreList.CheckedItems.Cast<string>().ToArray(),
                    clampYear(parse(fromYear, "Год от")),
                    clampYear(parse(toYear, "Год до")),
                    parse(fromMinutes, "Минут от"),
                    parse(toMinutes, "Минут до"));
                Rules.ValidateFilter(candidate);
                activeFilter = candidate;
                RestoreFilterInputs(); // Show the actual, clamped values to the user.
                RefreshLibrary();
            }
            catch (Exception ex) { Error(ex); RestoreFilterInputs(); }
        }, 190));
        filterStack.Controls.Add(Btn("Сбросить", (_, _) => { activeFilter = Filter.Empty; ShowLibrary(); }, 190));
        sidebar.Controls.Add(filterStack);

        var right = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(14, 0, 0, 0),
            Margin = Padding.Empty
        };
        right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var title = L("Каталог фильмов", 19, true);
        title.Dock = DockStyle.Fill;
        title.TextAlign = ContentAlignment.MiddleLeft;
        countLabel = L("", 11);
        countLabel.Dock = DockStyle.Fill;
        countLabel.TextAlign = ContentAlignment.MiddleLeft;
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(0, 3, 0, 3)
        };
        actions.Controls.Add(RatingButton(1, (_, _) => RateSelected(1)));
        actions.Controls.Add(RatingButton(-1, (_, _) => RateSelected(-1)));
        actions.Controls.Add(L("Повторное нажатие снимает оценку.", 9));

        grid = CreateGrid();
        right.Controls.Add(title, 0, 0);
        right.Controls.Add(countLabel, 0, 1);
        right.Controls.Add(actions, 0, 2);
        right.Controls.Add(grid, 0, 3);
        layout.Controls.Add(sidebar, 0, 0);
        layout.Controls.Add(right, 1, 0);
        content.Controls.Add(layout);
        RefreshLibrary();
    }
    private void RestoreFilterInputs()
    {
        fromYear.Text = activeFilter.FromYear?.ToString() ?? ""; toYear.Text = activeFilter.ToYear?.ToString() ?? "";
        fromMinutes.Text = activeFilter.FromMinutes?.ToString() ?? ""; toMinutes.Text = activeFilter.ToMinutes?.ToString() ?? "";
        for (int i = 0; i < genreList.Items.Count; i++) genreList.SetItemChecked(i, activeFilter.Genres.Contains((string)genreList.Items[i]));
    }
    private DataGridView CreateGrid()
    {
        var d = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToResizeColumns = false, AllowUserToResizeRows = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoGenerateColumns = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, BorderStyle = BorderStyle.None, BackgroundColor = Color.White, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None, RowTemplate = { Height = 32 } };
        d.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Название", DataPropertyName = "Title", FillWeight = 210, MinimumWidth = 160 });
        d.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Год", DataPropertyName = "Year", FillWeight = 45 });
        d.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Мин", DataPropertyName = "Minutes", FillWeight = 45 });
        d.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Жанры", DataPropertyName = "Genres", FillWeight = 150, MinimumWidth = 120 });
        d.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Оценка", DataPropertyName = "RatingText", FillWeight = 75, MinimumWidth = 90 });
        d.DefaultCellStyle.ForeColor = ink;
        d.DefaultCellStyle.BackColor = Color.White;
        d.ColumnHeadersVisible = true;
        d.ColumnHeadersHeight = 38;
        d.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        // Fixed column sizing: changing DataSource cannot redistribute widths
        // when a vertical scrollbar appears/disappears after filtering.
        d.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        d.AllowUserToOrderColumns = false;
        void FitColumns(object? sender, EventArgs e)
        {
            if (d.ClientSize.Width < 100) return;
            // Reserve enough room for the vertical scrollbar in BOTH states.
            // Only a real grid/window size change may resize the columns.
            int available = Math.Max(560, d.ClientSize.Width - 24);
            int title = (int)(available * 0.37);
            int year = (int)(available * 0.09);
            int duration = (int)(available * 0.09);
            int genres = (int)(available * 0.30);
            d.Columns[0].Width = title;
            d.Columns[1].Width = year;
            d.Columns[2].Width = duration;
            d.Columns[3].Width = genres;
            d.Columns[4].Width = available - title - year - duration - genres;
        }
        d.ClientSizeChanged += FitColumns;
        d.HandleCreated += FitColumns;
        return d;
    }
    private void FillGrid(DataGridView d, IEnumerable<Movie> data)
    {
        var items = data.Select(m => new MovieRow(m)).ToList();
        d.DataSource = items;
        // Binding may not have created rows yet (e.g. on a hidden/new recommendations grid).
        if (d.Rows.Count > 0)
        {
            d.ClearSelection();
            d.Rows[0].Selected = true;
            d.CurrentCell = d.Rows[0].Cells[0];
        }
    }
    private Movie? SelectedFromGrid(DataGridView? g) => g?.CurrentRow?.DataBoundItem is MovieRow row ? row.Movie : null;
    private void RefreshLibrary()
    {
        if (grid is null || countLabel is null) return;
        var items = allMovies.Where(m => Rules.Matches(m, activeFilter)).ToList();
        countLabel.Text = $"Найдено: {items.Count}" + (items.Count == 0 ? " — Фильмы не найдены. Измените фильтры." : "");
        FillGrid(grid, items);
    }
    private void RateSelected(int value)
    {
        var movie = SelectedFromGrid(grid);
        if (movie is null) { MessageBox.Show("Сначала выберите фильм."); return; }
        try { db.Rate(userId, movie.Id, value); ShowLibrary(); }
        catch (Exception ex) { Error(ex); }
    }
    private void ShowRoulette()
    {
        try { LoadMovies(); } catch (Exception ex) { Error(ex); return; }
        Clear("Рулетка");
        content.Controls.Add(L("Рулетка фильмов", 21, true));
        var pane = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, Padding = new Padding(25), WrapContents = false, AutoScroll = true };
        pane.Controls.Add(L("Случайный фильм выбирается среди подходящих под фильтры в библиотеке.", 11));
        selectedMovie = null;
        movieCard = L("Нажмите «Случайный фильм»", 15, true);
        movieCard.MaximumSize = new Size(760, 0);
        statusLabel = L("", 10);
        pane.Controls.Add(movieCard);
        pane.Controls.Add(statusLabel);
        Button? spinButton = null;
        spinButton = Btn("Случайный фильм", (_, _) =>
        {
            try
            {
                // Every click performs a new selection; when possible, avoid the movie just shown.
                LoadMovies();
                var candidates = allMovies.Where(m => Rules.Matches(m, activeFilter)).ToList();
                if (candidates.Count == 0)
                {
                    selectedMovie = null;
                    movieCard!.Text = "Фильмы не найдены. Измените фильтры.";
                    statusLabel!.Text = "";
                    return;
                }
                selectedMovie = Rules.PickNext(candidates, selectedMovie?.Id);
                movieCard!.Text = $"{selectedMovie.Title}\n{selectedMovie.Year} год  •  {selectedMovie.Minutes} минут\n{selectedMovie.Genres}";
                statusLabel!.Text = $"Кандидатов: {candidates.Count}. Текущая оценка: {RatingSymbol(selectedMovie.Rating)}";
                spinButton!.Text = "Крутить ещё раз";
            }
            catch (Exception ex) { Error(ex); }
        }, 220);
        pane.Controls.Add(spinButton);
        pane.Controls.Add(RatingButton(1, (_, _) => RateRoulette(1)));
        pane.Controls.Add(RatingButton(-1, (_, _) => RateRoulette(-1)));
        content.Controls.Add(pane);
    }
    private void RateRoulette(int rating)
    {
        if (selectedMovie is null) { MessageBox.Show("Сначала выберите фильм."); return; }
        try
        {
            db.Rate(userId, selectedMovie.Id, rating);
            LoadMovies();
            selectedMovie = allMovies.First(m => m.Id == selectedMovie.Id);
            statusLabel!.Text = $"Оценка сохранена: {RatingSymbol(selectedMovie.Rating)}";
        }
        catch (Exception ex) { Error(ex); }
    }
    private void ShowRecommendations()
    {
        try { LoadMovies(); } catch (Exception ex) { Error(ex); return; }
        Clear("Рекомендации");
        var recommendations = Rules.Recommend(allMovies);

        // The layout reserves separate rows for the heading, explanation and
        // rating buttons. The grid occupies only the remaining area.
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = Padding.Empty,
            Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var title = L("Рекомендации", 20, true);
        title.Dock = DockStyle.Fill;
        title.TextAlign = ContentAlignment.MiddleLeft;
        var note = L(allMovies.All(m => m.Rating == 0)
            ? "Оцените несколько фильмов, чтобы рекомендации учитывали ваши предпочтения."
            : "До 20 неоценённых фильмов, отсортированных по сумме жанровых баллов.", 11);
        note.Dock = DockStyle.Fill;
        note.TextAlign = ContentAlignment.MiddleLeft;

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(0, 3, 0, 3),
            Margin = Padding.Empty
        };
        var d = CreateGrid();
        buttons.Controls.Add(RatingButton(1, (_, _) => RateRecommendation(d, 1)));
        buttons.Controls.Add(RatingButton(-1, (_, _) => RateRecommendation(d, -1)));

        layout.Controls.Add(title, 0, 0);
        layout.Controls.Add(note, 0, 1);
        layout.Controls.Add(buttons, 0, 2);
        layout.Controls.Add(d, 0, 3);
        content.Controls.Add(layout);
        // Populate only after the control is placed in its final container.
        // Do not access Rows[0] while WinForms creates the bound rows.
        d.DataSource = recommendations.Select(x => new MovieRow(x.Movie)).ToList();
    }
    private void RateRecommendation(DataGridView d, int rating)
    {
        var item = SelectedFromGrid(d);
        if (item is null) return;
        try { db.Rate(userId, item.Id, rating); ShowRecommendations(); } catch (Exception ex) { Error(ex); }
    }
    private static string RatingSymbol(int rating) => rating switch { 1 => "♥ Нравится", -1 => "✕ Не нравится", _ => "Нет оценки" };
    private sealed class MovieRow(Movie movie)
    {
        public Movie Movie { get; } = movie;
        public string Title => Movie.Title;
        public int Year => Movie.Year;
        public int Minutes => Movie.Minutes;
        public string Genres => Movie.Genres;
        public string RatingText => RatingSymbol(Movie.Rating);
    }
    private void ShowHelp()
    {
        Clear("Справка");
        var help = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = content.BackColor, Font = new Font("Segoe UI", 12), Text = "БИБЛИОТЕКА ФИЛЬМОВ\n\n1. Библиотека: выберите фильм в таблице и поставьте лайк или дизлайк. Повторное нажатие той же оценки снимает её.\n\n2. Фильтры: отметьте один или несколько жанров (все выбранные жанры должны присутствовать), задайте год и длительность (И). Годы за пределами каталога автоматически корректируются до его границ. Пустые границы не учитываются. Сброс отменяет все фильтры. Ошибка ввода не заменяет прежние фильтры.\n\n3. Рулетка: случайно выбирает фильм из каталога с активными фильтрами. Фильм может повториться. Если вариантов нет, появится сообщение.\n\n4. Рекомендации: за каждый лайк жанр получает +1, за дизлайк -1. Сумма жанров определяет порядок 20 неоценённых фильмов. Рекомендации не зависят от фильтров библиотеки.\n\n5. Аккаунты: оценки принадлежат только текущему пользователю. Пароли хранятся с солью и хешем PBKDF2.\n\nДанные приложения: %LOCALAPPDATA%\\MovieLibraryStudent\\app.db" };
        content.Controls.Add(help);
    }
}
