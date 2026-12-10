using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using StageTourCustomSongs.Library;

namespace StageTourCustomSongs.Installer;

/// <summary>One window: where the game is, which song folders to use, and Install or Uninstall.</summary>
public sealed class SetupForm : Form
{
    private const string Title = "Stage Tour Custom Songs";
    private const string ModVersion = "0.1.0";

    private readonly TextBox _gamePath = new() { Dock = DockStyle.Fill };
    private readonly Label _gameStatus = new() { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 2, 0, 8) };
    private readonly ListBox _songFolders = new() { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly Button _install = new() { Text = "Install", AutoSize = true };
    private readonly Button _uninstall = new() { Text = "Uninstall", AutoSize = true };
    private readonly Label _progress = new() { AutoSize = true, Dock = DockStyle.Fill, ForeColor = SystemColors.GrayText };
    private string? _foldersLoadedFrom;

    public SetupForm()
    {
        Text = $"{Title} {ModVersion} Setup";
        Font = SystemFonts.MessageBoxFont;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(640, 520);
        Size = new Size(720, 560);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 2, RowCount = 9 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var intro = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Padding = new Padding(0, 0, 0, 10),
            Text = "Adds your custom songs (folders with a song.ini and a notes.mid or notes.chart) to Stage Tour's music library.\n\n" +
                   "Offline play only: custom songs are hidden in online rooms and nothing about them is sent online.",
        };
        layout.Controls.Add(intro, 0, 0);
        layout.SetColumnSpan(intro, 2);

        layout.Controls.Add(Heading("Stage Tour folder"), 0, 1);
        layout.SetColumnSpan(layout.GetControlFromPosition(0, 1), 2);
        layout.Controls.Add(_gamePath, 0, 2);
        var browseGame = new Button { Text = "Browse...", AutoSize = true };
        layout.Controls.Add(browseGame, 1, 2);
        layout.Controls.Add(_gameStatus, 0, 3);
        layout.SetColumnSpan(_gameStatus, 2);

        layout.Controls.Add(Heading("Song folders (every song inside them is added, however deep)"), 0, 4);
        layout.SetColumnSpan(layout.GetControlFromPosition(0, 4), 2);
        layout.Controls.Add(_songFolders, 0, 5);
        var folderButtons = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        var addFolder = new Button { Text = "Add...", AutoSize = true };
        var removeFolder = new Button { Text = "Remove", AutoSize = true };
        folderButtons.Controls.AddRange(new Control[] { addFolder, removeFolder });
        layout.Controls.Add(folderButtons, 1, 5);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        layout.Controls.Add(_progress, 0, 6);
        layout.SetColumnSpan(_progress, 2);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 0) };
        var close = new Button { Text = "Close", AutoSize = true };
        buttons.Controls.AddRange(new Control[] { close, _uninstall, _install });
        layout.Controls.Add(buttons, 0, 7);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);

        browseGame.Click += (_, _) => BrowseGame();
        addFolder.Click += (_, _) => AddSongFolder();
        removeFolder.Click += (_, _) =>
        {
            if (_songFolders.SelectedIndex >= 0) _songFolders.Items.RemoveAt(_songFolders.SelectedIndex);
        };
        _gamePath.TextChanged += (_, _) => Refresh(loadFolders: true);
        _install.Click += async (_, _) => await Install();
        _uninstall.Click += (_, _) => Uninstall();
        close.Click += (_, _) => Close();
        AcceptButton = _install;
        CancelButton = close;

        _gamePath.Text = GameFolder.FindInSteam() ?? "";
        Refresh(loadFolders: true);
    }

    private static Label Heading(string text) =>
        new() { Text = text, AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont, FontStyle.Bold), Padding = new Padding(0, 4, 0, 2) };

    private GameFolder? Game => _gamePath.Text.Trim().Length == 0 ? null : TryGame(_gamePath.Text.Trim());

    private static GameFolder? TryGame(string path)
    {
        try
        {
            return new GameFolder(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private void Refresh(bool loadFolders)
    {
        var game = Game;
        if (game is null || !game.HasGame)
        {
            _gameStatus.Text = "Stage Tour was not found here. Choose the folder that has StageTour.exe in it.";
            _gameStatus.ForeColor = Color.Firebrick;
            _install.Enabled = _uninstall.Enabled = false;
            return;
        }

        _gameStatus.ForeColor = SystemColors.ControlText;
        _gameStatus.Text = (game.HasMod ? "The mod is installed. Install again to update it or change song folders." : "Stage Tour found.") + " " +
                           (game.HasMelonLoader
                               ? "MelonLoader is installed."
                               : $"MelonLoader (the mod loader) is not installed yet: Install downloads version {MelonLoaderDownload.Version} " +
                                 $"({MelonLoaderDownload.SizeText}) from its official GitHub release.");
        _install.Enabled = true;
        _uninstall.Enabled = game.HasMod;

        if (loadFolders && !string.Equals(_foldersLoadedFrom, game.SettingsPath, StringComparison.OrdinalIgnoreCase))
        {
            _foldersLoadedFrom = game.SettingsPath;
            _songFolders.Items.Clear();
            foreach (var folder in ModSettings.ReadSongFolders(game.SettingsPath)) _songFolders.Items.Add(folder);
        }
    }

    private void BrowseGame()
    {
        using var dialog = new FolderBrowserDialog { Description = "Choose the Stage Tour folder (the one with StageTour.exe in it)", ShowNewFolderButton = false };
        if (Directory.Exists(_gamePath.Text)) dialog.SelectedPath = _gamePath.Text;
        if (dialog.ShowDialog(this) == DialogResult.OK) _gamePath.Text = dialog.SelectedPath;
    }

    private void AddSongFolder()
    {
        using var dialog = new FolderBrowserDialog { Description = "Choose a folder of custom songs", ShowNewFolderButton = false };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var folder = dialog.SelectedPath;
        if (!_songFolders.Items.Cast<string>().Any(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase))) _songFolders.Items.Add(folder);
    }

    private bool GameClosed()
    {
        if (!GameFolder.GameIsRunning) return true;
        MessageBox.Show(this, "Stage Tour is running. Close it first, then try again.", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return false;
    }

    private async Task Install()
    {
        var game = Game;
        if (game is null || !game.HasGame || !GameClosed()) return;
        if (_songFolders.Items.Count == 0 &&
            MessageBox.Show(this, "No song folders are chosen, so no custom songs will be added. Install anyway?", Title,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        var installedMelonLoader = false;
        Enabled = false;
        try
        {
            if (!game.HasMelonLoader)
            {
                await MelonLoaderDownload.InstallAsync(game, new Progress<string>(text => _progress.Text = text));
                installedMelonLoader = true;
            }

            _progress.Text = "Installing the mod";
            game.InstallMod();
            ModSettings.SetSongFolders(game.SettingsPath, _songFolders.Items.Cast<string>());
            _progress.Text = "";
            MessageBox.Show(this,
                "Installed. Start Stage Tour from Steam.\n\n" +
                (installedMelonLoader ? "The first start with MelonLoader takes a minute or two while it sets itself up.\n\n" : "") +
                "The first song search converts every song, which can take a few minutes; a box in the corner shows its progress. " +
                "Later starts only convert new or changed songs.\n\n" +
                "Custom songs are for offline play: they are hidden in online rooms.",
                Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception e)
        {
            _progress.Text = "";
            MessageBox.Show(this, "Installing failed: " + e.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            Enabled = true;
            Refresh(loadFolders: false);
        }
    }

    private void Uninstall()
    {
        var game = Game;
        if (game is null || !game.HasMod || !GameClosed()) return;
        var answer = MessageBox.Show(this,
            "Remove the mod?\n\nYes also deletes its settings and song cache. No keeps them, so reinstalling needs no rescan.",
            Title, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (answer == DialogResult.Cancel) return;
        try
        {
            game.Uninstall(settingsToo: answer == DialogResult.Yes);
            MessageBox.Show(this, "The mod is removed. MelonLoader stays installed, since other mods may use it.",
                Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception e)
        {
            MessageBox.Show(this, "Removing failed: " + e.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        _foldersLoadedFrom = null;
        Refresh(loadFolders: true);
    }

    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new SetupForm());
    }
}
