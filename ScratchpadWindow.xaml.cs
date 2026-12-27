using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Taskbar;

public partial class ScratchpadWindow : Window
{
    private static readonly string NotePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OrbitalBar",
        "scratchpad.txt");

    private bool _isLoading = true;

    public ScratchpadWindow()
    {
        InitializeComponent();
        LoadNote();
    }

    private void LoadNote()
    {
        try
        {
            if (File.Exists(NotePath))
                NoteBox.Text = File.ReadAllText(NotePath);
        }
        catch { }
        finally
        {
            _isLoading = false;
        }
    }

    private void NoteBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(NotePath)!);
            File.WriteAllText(NotePath, NoteBox.Text);
        }
        catch { }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void CopyAll_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(NoteBox.Text))
            Clipboard.SetText(NoteBox.Text);
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        NoteBox.Clear();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
