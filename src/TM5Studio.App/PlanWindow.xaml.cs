using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Studio;

public partial class PlanWindow : Window
{
    readonly string folder;
    readonly List<CheckBox> boxes = [];
    internal TestPlan Result { get; private set; }

    internal PlanWindow(string folder, TestPlan current)
    {
        this.folder = folder;
        Result = current;
        InitializeComponent();
        WindowFit.Attach(this, 480, 630, (w, _) => new Size(480, w < 600 ? 735 : 630));
        Fade.ItemsSource = new[] { 10, 60, 300 };
        foreach (var algorithm in MemCoreProgress.Plan)
        {
            var box = new CheckBox { Content = $"{boxes.Count + 1:00}   {algorithm.Name}",
                Height = 27, Foreground = Foreground, VerticalContentAlignment = VerticalAlignment.Center };
            boxes.Add(box);
            Choices.Children.Add(box);
            box.Checked += (_, _) => Describe();
            box.Unchecked += (_, _) => Describe();
        }
        Fade.SelectionChanged += (_, _) => Describe();
        Display(current);
        try { Saved.ItemsSource = SavedPlan.Load(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { Status.Text = "Не удалось открыть наборы. Файл сохранён без изменений."; }
    }

    int Mask => boxes.Select((box, i) => box.IsChecked == true ? 1 << i : 0).Sum();
    void Describe() => Summary.Text = new TestPlan(Mask, Fade.SelectedItem as int? ?? 10).Summary;
    void Display(TestPlan plan)
    {
        Fade.SelectedItem = plan.FadeSeconds;
        Seed.Text = plan.Seed.ToString();
        for (int i = 0; i < boxes.Count; ++i) boxes[i].IsChecked = plan.Has(i);
        Describe();
    }
    void All(object sender, RoutedEventArgs e) => boxes.ForEach(box => box.IsChecked = true);
    void Reset(object sender, RoutedEventArgs e) => Display(TestPlan.Default);
    void LoadSaved(object sender, SelectionChangedEventArgs e)
    {
        if (Saved.SelectedItem is SavedPlan saved) Display(saved.Plan);
    }
    bool Read()
    {
        if (Mask == 0) { Status.Text = "Выберите хотя бы один алгоритм."; return false; }
        if (!int.TryParse(Seed.Text, out int seed) || seed < 1)
        { Status.Text = "Начальное число должно быть от 1 до 2147483647."; return false; }
        Result = new(Mask, (int)Fade.SelectedItem, seed);
        return true;
    }
    void Apply(object sender, RoutedEventArgs e)
    {
        if (Read()) DialogResult = true;
    }
    void Save(object sender, RoutedEventArgs e)
    {
        if (!Read()) return;
        try
        {
            var saved = new SavedPlan(ProfileName.Text.Trim(), Result);
            saved.Save(folder);
            Saved.ItemsSource = SavedPlan.Load(folder);
            Saved.SelectedItem = saved;
            Status.Text = $"Сохранено — {saved.Name}. Нажмите «Применить» для выбора.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { Status.Text = "Не удалось сохранить. Проверьте имя, доступ к папке и файл наборов."; }
    }
}
