using System.Windows;
using System.Windows.Input;
using OurSky.Capture;
using OurSky.Sessions;

namespace OurSky.Desktop;

public partial class SourcePickerWindow : Window
{
    private readonly IntPtr? _excludeHwnd;

    public ObservationSource? SelectedSource { get; private set; }

    public SourcePickerWindow(IntPtr? excludeHwnd = null)
    {
        _excludeHwnd = excludeHwnd;
        InitializeComponent();
        Loaded += (_, _) => Reload();
    }

    private void Reload()
    {
        var items = new List<SourceListItem>();
        foreach (var d in ObservationSourceEnumerator.ListDisplays())
        {
            items.Add(new SourceListItem(d, "[显示器] " + d.DisplayName));
        }

        foreach (var w in ObservationSourceEnumerator.ListWindows(_excludeHwnd))
        {
            items.Add(new SourceListItem(w, "[窗口] " + w.DisplayName));
        }

        SourceList.ItemsSource = items;
        if (items.Count > 0)
        {
            SourceList.SelectedIndex = 0;
        }
    }

    private void RefreshButton_OnClick(object sender, RoutedEventArgs e) => Reload();

    private void CancelButton_OnClick(object sender, RoutedEventArgs e)
    {
        SelectedSource = null;
        DialogResult = false;
        Close();
    }

    private void OkButton_OnClick(object sender, RoutedEventArgs e) => AcceptSelection();

    private void SourceList_OnMouseDoubleClick(object sender, MouseButtonEventArgs e) => AcceptSelection();

    private void AcceptSelection()
    {
        if (SourceList.SelectedItem is not SourceListItem item)
        {
            MessageBox.Show(this, "请先选择一个观察源。", "OurSky");
            return;
        }

        if (item.Source.Kind == ObservationSourceKind.Window
            && !ObservationSourceEnumerator.IsWindowAlive(item.Source))
        {
            MessageBox.Show(this, "该窗口已关闭，请刷新后重选。", "OurSky");
            Reload();
            return;
        }

        if (item.Source.Kind == ObservationSourceKind.Window
            && ObservationSourceEnumerator.IsWindowMinimized(item.Source))
        {
            MessageBox.Show(this, "窗口已最小化，请恢复后再选。", "OurSky");
            return;
        }

        SelectedSource = item.Source;
        DialogResult = true;
        Close();
    }

    private sealed class SourceListItem
    {
        public SourceListItem(ObservationSource source, string displayName)
        {
            Source = source;
            DisplayName = displayName;
        }

        public ObservationSource Source { get; }
        public string DisplayName { get; }
    }
}
