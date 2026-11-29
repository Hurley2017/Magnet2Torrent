using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using Magnet2Torrent.Models;

namespace Magnet2Torrent.Views;

public partial class FilePickerWindow : Window
{
    public MediaFileOption? SelectedFile { get; private set; }

    public FilePickerWindow(string title, IReadOnlyList<MediaFileOption> options)
    {
        InitializeComponent();
        HeaderTitle.Text = string.IsNullOrWhiteSpace(title) ? "Choose media file to play" : title;
        FilesListBox.ItemsSource = options;
        if (options.Count > 0) FilesListBox.SelectedIndex = 0;
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        SelectedFile = FilesListBox.SelectedItem as MediaFileOption;
        if (SelectedFile != null)
        {
            DialogResult = true;
            Close();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void FilesListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FilesListBox.SelectedItem is MediaFileOption opt)
        {
            SelectedFile = opt;
            DialogResult = true;
            Close();
        }
    }
}
