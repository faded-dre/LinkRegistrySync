using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using ClosedXML.Excel;
using Microsoft.Win32;

namespace LinkRegistrySync.Views
{
    public partial class RegistryBuilderWindow : Window
    {
        private readonly ObservableCollection<BuilderLinkItem> _items = new();

        public RegistryBuilderWindow()
        {
            InitializeComponent();
            BuilderList.ItemsSource = _items;
        }

        private void AddFiles_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Revit Files (*.rvt)|*.rvt",
                Multiselect = true,
                Title = "Выберите файлы связей (.rvt)"
            };

            if (dialog.ShowDialog() != true)
                return;

            foreach (string path in dialog.FileNames)
            {
                if (_items.Any(i => string.Equals(i.FilePath, path, StringComparison.OrdinalIgnoreCase)))
                    continue;

                _items.Add(new BuilderLinkItem
                {
                    FilePath = path,
                    WorksetName = GuessWorksetName(Path.GetFileNameWithoutExtension(path)),
                    Positioning = "Shared"
                });
            }

            UpdateCount();
        }

        private void RemoveItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button btn && btn.Tag is BuilderLinkItem item)
            {
                _items.Remove(item);
                UpdateCount();
            }
        }

        private void Clear_Click(object sender, RoutedEventArgs e)
        {
            _items.Clear();
            UpdateCount();
        }

        private void SaveExcel_Click(object sender, RoutedEventArgs e)
        {
            if (_items.Count == 0)
            {
                MessageBox.Show("Добавьте хотя бы один файл .rvt.", "Пустой список",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var saveDialog = new SaveFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx",
                FileName = "Реестр_связей.xlsx",
                Title = "Сохранить новый реестр связей"
            };

            if (saveDialog.ShowDialog() != true)
                return;

            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                string? resourceName = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith("Revit_Link_Registry_Template.xlsx", StringComparison.OrdinalIgnoreCase));

                if (resourceName == null)
                    throw new FileNotFoundException("Встроенный шаблон Revit_Link_Registry_Template.xlsx не найден.");

                using Stream? stream = asm.GetManifestResourceStream(resourceName);
                using var wb = new XLWorkbook(stream);
                var ws = wb.Worksheets.First();

                int lastRow = ws.LastRowUsed()?.RowNumber() ?? 2;
                for (int r = 2; r <= Math.Max(lastRow, 30); r++)
                    ws.Range(r, 1, r, 4).Clear(XLClearOptions.Contents);

                int row = 2;
                foreach (var item in _items)
                {
                    ws.Cell(row, 1).Value = item.FilePath;
                    ws.Cell(row, 2).Value = item.WorksetName?.Trim() ?? string.Empty;
                    ws.Cell(row, 3).Value = item.Positioning;
                    ws.Cell(row, 4).Value = item.FileName;
                    row++;
                }

                wb.SaveAs(saveDialog.FileName);
                MessageBox.Show($"Реестр сохранен:\n{saveDialog.FileName}", "Готово",
                    MessageBoxButton.OK, MessageBoxImage.Information);

                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка сохранения:\n{ex.Message}", "Ошибка",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UpdateCount() => CountText.Text = $"Файлов: {_items.Count}";

        private static string GuessWorksetName(string fileName)
        {
            string upper = fileName.ToUpperInvariant();
            string[] disciplines = { "АР", "АС", "КР", "КЖ", "КМ", "ОВ", "ВК", "ЭОМ", "СС", "ГП", "ТХ" };
            foreach (string code in disciplines)
            {
                if (upper.Contains("_" + code + "_") || upper.EndsWith("_" + code) || upper.Contains(" " + code + " "))
                    return $"0.Связь = {code}";
            }
            return "0.Связь = ";
        }
    }

    public class BuilderLinkItem : INotifyPropertyChanged
    {
        private string _worksetName = string.Empty;
        private string _positioning = "Shared";

        public string FilePath { get; set; } = string.Empty;
        public string FileName => Path.GetFileName(FilePath);

        public string WorksetName
        {
            get => _worksetName;
            set { _worksetName = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(WorksetName))); }
        }

        public string Positioning
        {
            get => _positioning;
            set { _positioning = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Positioning))); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}