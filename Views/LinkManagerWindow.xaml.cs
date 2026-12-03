using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using LinkRegistrySync.Models;
using LinkRegistrySync.Services;
using Microsoft.Win32;

namespace LinkRegistrySync.Views
{
    public partial class LinkManagerWindow : Window
    {
        private static readonly string SettingsFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LinkRegistrySync",
            "last_registry.txt");

        private readonly HashSet<string> _projectLinkNames;
        private readonly List<string> _projectWorksets;

        private readonly ObservableCollection<RegistryLinkItem> _registryItems = new();
        private readonly ObservableCollection<ExistingProjectLinkItem> _existingItems = new();

        public List<LinkEntry> SelectedEntries =>
            _registryItems
                .Where(i => i.IsSelected)
                .Select(i => new LinkEntry(
                    i.Source.FilePath ?? string.Empty,
                    i.WorksetName?.Trim() ?? string.Empty,
                    i.Source.Positioning ?? string.Empty))
                .ToList();

        public string? CoordDonorFileName =>
            _registryItems.FirstOrDefault(i => i.IsSelected && i.IsCoordDonor)?.LinkName;

        public HashSet<string> LinksToDelete =>
            new HashSet<string>(
                _existingItems
                    .Where(i => !i.IsInRegistry && i.IsMarkedForDeletion)
                    .Select(i => i.LinkName),
                StringComparer.OrdinalIgnoreCase);

        public LinkManagerWindow(IEnumerable<string> projectLinkNames, IEnumerable<string> projectWorksets)
        {
            InitializeComponent();

            _projectLinkNames = new HashSet<string>(projectLinkNames, StringComparer.OrdinalIgnoreCase);
            _projectWorksets = projectWorksets
                .Where(w => !string.IsNullOrWhiteSpace(w))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(w => w)
                .ToList();

            RegistryLinksControl.ItemsSource = _registryItems;
            ExistingLinksControl.ItemsSource = _existingItems;

            RefreshExistingLinksComparison();
            LoadLastRegistryPath();
        }

        private void LoadLastRegistryPath()
        {
            try
            {
                if (File.Exists(SettingsFile))
                {
                    string savedPath = File.ReadAllText(SettingsFile).Trim();
                    if (File.Exists(savedPath))
                        LoadRegistry(savedPath);
                }
            }
            catch { }
        }

        private static void SaveLastRegistryPath(string path)
        {
            try
            {
                string? dir = Path.GetDirectoryName(SettingsFile);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                File.WriteAllText(SettingsFile, path);
            }
            catch { }
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx",
                Title = "Выберите реестр связей (.xlsx)"
            };

            if (!string.IsNullOrWhiteSpace(RegistryPathBox.Text) && File.Exists(RegistryPathBox.Text))
                dialog.InitialDirectory = Path.GetDirectoryName(RegistryPathBox.Text);

            if (dialog.ShowDialog() == true)
                LoadRegistry(dialog.FileName);
        }

        private void LoadRegistry(string filePath)
        {
            try
            {
                List<LinkEntry> entries = RegistryReader.Read(filePath);

                var allWorksets = new List<string>(_projectWorksets);
                foreach (var ws in entries.Select(e => e.WorksetName).Where(w => !string.IsNullOrWhiteSpace(w)))
                {
                    if (!allWorksets.Contains(ws!, StringComparer.OrdinalIgnoreCase))
                        allWorksets.Add(ws!);
                }
                allWorksets.Sort(StringComparer.OrdinalIgnoreCase);

                _registryItems.Clear();
                foreach (var entry in entries)
                {
                    string linkName = ExtractFileName(entry.FilePath ?? string.Empty);
                    bool alreadyInProject = _projectLinkNames.Contains(linkName);
                    _registryItems.Add(new RegistryLinkItem(entry, alreadyInProject, allWorksets));
                }

                RegistryPathBox.Text = filePath;
                SaveLastRegistryPath(filePath);
                RegistryStatusText.Text = $"Связей в реестре: {_registryItems.Count}";

                RefreshExistingLinksComparison();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Не удалось прочитать реестр:\n{ex.Message}",
                    "Ошибка чтения Excel",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void RefreshExistingLinksComparison()
        {
            var registryFileNames = new HashSet<string>(
                _registryItems.Select(i => i.LinkName),
                StringComparer.OrdinalIgnoreCase);

            _existingItems.Clear();
            int extraCount = 0;

            foreach (string projLink in _projectLinkNames.OrderBy(n => n))
            {
                bool inRegistry = registryFileNames.Contains(projLink);
                if (!inRegistry)
                    extraCount++;

                _existingItems.Add(new ExistingProjectLinkItem(projLink, inRegistry));
            }

            ExistingStatusText.Text = $"В проекте: {_existingItems.Count} (лишних: {extraCount})";
        }

        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _registryItems)
                item.IsSelected = true;
        }

        private void UnselectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _registryItems)
                item.IsSelected = false;
        }

        private void ClearDonor_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _registryItems)
                item.IsCoordDonor = false;
        }

        private void KeepAllExtra_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _existingItems.Where(i => !i.IsInRegistry))
                item.IsMarkedForDeletion = false;
        }

        private void DeleteAllExtra_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _existingItems.Where(i => !i.IsInRegistry))
                item.IsMarkedForDeletion = true;
        }

        private void ApplyButton_Click(object sender, RoutedEventArgs e)
        {
            if (_registryItems.Count == 0 && LinksToDelete.Count == 0)
            {
                MessageBox.Show("Выберите файл реестра со связями.", "Нет данных",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            DialogResult = true;
            Close();
        }

        private static string ExtractFileName(string path)
        {
            return string.IsNullOrWhiteSpace(path)
                ? string.Empty
                : Path.GetFileName(path.Replace('/', '\\'));
        }
    }

    public class RegistryLinkItem : INotifyPropertyChanged
    {
        private bool _isSelected = true;
        private bool _isCoordDonor;
        private string _worksetName;

        public LinkEntry Source { get; }
        public List<string> AvailableWorksets { get; }
        public bool IsAlreadyInProject { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    if (!value && _isCoordDonor)
                        IsCoordDonor = false;
                    OnPropertyChanged(nameof(IsSelected));
                }
            }
        }

        public bool IsCoordDonor
        {
            get => _isCoordDonor;
            set
            {
                if (_isCoordDonor != value)
                {
                    _isCoordDonor = value;
                    if (value && !IsSelected)
                        IsSelected = true;
                    OnPropertyChanged(nameof(IsCoordDonor));
                }
            }
        }

        public string WorksetName
        {
            get => _worksetName;
            set
            {
                if (_worksetName != value)
                {
                    _worksetName = value;
                    OnPropertyChanged(nameof(WorksetName));
                }
            }
        }

        public string FullPath => Source.FilePath ?? string.Empty;

        public string LinkName =>
            string.IsNullOrWhiteSpace(Source.FilePath)
                ? string.Empty
                : Path.GetFileName(Source.FilePath.Replace('/', '\\'));

        public string PositioningDisplay =>
            string.Equals(Source.Positioning?.Trim(), "Origin", StringComparison.OrdinalIgnoreCase)
                ? "Совмещение начал"
                : "Общие координаты";

        public string ProjectStatusText =>
            IsAlreadyInProject ? "Уже загружена в проект (будет обновлена)" : "Новая связь (будет добавлена)";

        public Brush ProjectStatusBrush =>
            IsAlreadyInProject
                ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#15803D"))
                : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#64748B"));

        public RegistryLinkItem(LinkEntry source, bool isAlreadyInProject, List<string> availableWorksets)
        {
            Source = source;
            IsAlreadyInProject = isAlreadyInProject;
            AvailableWorksets = availableWorksets;
            _worksetName = source.WorksetName ?? string.Empty;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged(string propName) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
    }

    public class ExistingProjectLinkItem : INotifyPropertyChanged
    {
        private bool _isMarkedForDeletion;

        public string LinkName { get; }
        public bool IsInRegistry { get; }

        public bool IsMarkedForDeletion
        {
            get => _isMarkedForDeletion;
            set
            {
                if (_isMarkedForDeletion != value)
                {
                    _isMarkedForDeletion = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsMarkedForDeletion)));
                }
            }
        }

        public string StatusText => IsInRegistry ? "Совпадает с реестром" : "Нет в реестре";

        public Brush BadgeBackground =>
            IsInRegistry
                ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DCFCE7"))
                : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEF3C7"));

        public Brush BadgeForeground =>
            IsInRegistry
                ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#166534"))
                : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B45309"));

        public Visibility DeleteCheckboxVisibility =>
            IsInRegistry ? Visibility.Collapsed : Visibility.Visible;

        public ExistingProjectLinkItem(string linkName, bool isInRegistry)
        {
            LinkName = linkName;
            IsInRegistry = isInRegistry;
            _isMarkedForDeletion = false;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}