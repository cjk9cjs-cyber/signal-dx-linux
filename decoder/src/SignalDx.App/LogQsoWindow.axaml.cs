using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SignalDx.Models;

namespace SignalDx;

public partial class LogQsoWindow : Window
{
    public QsoEntry Entry { get; }

    public LogQsoWindow() : this(new QsoEntry())
    {
    }

    public LogQsoWindow(QsoEntry entry)
    {
        InitializeComponent();
        Entry = entry;
        DxCallBox.Text = entry.DxCall;
        DxGridBox.Text = entry.DxGrid;
        MyCallBox.Text = entry.MyCall;
        MyGridBox.Text = entry.MyGrid;
        BandBox.Text = entry.Band;
        ModeBox.Text = entry.Mode;
        DialBox.Text = entry.DialMhz.ToString("0.000000", CultureInfo.InvariantCulture);
        SentBox.Text = entry.SentRst;
        RcvdBox.Text = entry.RcvdRst;
        CommentBox.Text = entry.Comment;
        StartUtcText.Text = entry.UtcStart.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        EndUtcText.Text = (entry.UtcEnd ?? DateTime.UtcNow).ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    void OnLog(object? sender, RoutedEventArgs e)
    {
        Entry.DxCall = (DxCallBox.Text ?? "").Trim().ToUpperInvariant();
        Entry.DxGrid = (DxGridBox.Text ?? "").Trim().ToUpperInvariant();
        Entry.MyCall = (MyCallBox.Text ?? "").Trim().ToUpperInvariant();
        Entry.MyGrid = (MyGridBox.Text ?? "").Trim().ToUpperInvariant();
        Entry.Band = (BandBox.Text ?? "").Trim();
        Entry.Mode = (ModeBox.Text ?? "").Trim();
        if (double.TryParse(DialBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double mhz) ||
            double.TryParse(DialBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out mhz))
            Entry.DialMhz = mhz;
        Entry.SentRst = (SentBox.Text ?? "").Trim();
        Entry.RcvdRst = (RcvdBox.Text ?? "").Trim();
        Entry.Comment = (CommentBox.Text ?? "").Trim();
        Entry.UtcEnd ??= DateTime.UtcNow;
        Close(true);
    }

    void OnSkip(object? sender, RoutedEventArgs e) => Close(false);
}
