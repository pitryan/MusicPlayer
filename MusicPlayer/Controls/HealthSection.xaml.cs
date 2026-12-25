using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MusicPlayer.Helpers;
using MusicPlayer.ViewModels;

namespace MusicPlayer.Controls;

/// <summary>Satu bagian di halaman Library Health. Tombolnya hanya membersihkan file yang masih tercentang.</summary>
public sealed partial class HealthSection : UserControl
{
    private bool _busy;
    private bool _requiresSelection = true;

    public HealthSection()
    {
        InitializeComponent();
        Animations.AttachVisibilityFade(FileList, StatusText);
    }

    public string Title
    {
        get => TitleText.Text;
        set => TitleText.Text = value;
    }

    public string Description
    {
        get => DescriptionText.Text;
        set => DescriptionText.Text = value;
    }

    public string ActionText
    {
        get => ActionButton.Content as string ?? "";
        set => ActionButton.Content = value;
    }

    /// <summary>Teks tombol kedua di sebelah tombol utama; kosong menyembunyikannya.</summary>
    public string SecondaryActionText
    {
        get => SecondaryButton.Content as string ?? "";
        set
        {
            SecondaryButton.Content = value;
            SecondaryButton.Visibility = value.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>Tombol diklik; file yang dipilih ada di <see cref="SelectedRows"/>.</summary>
    public event EventHandler? ActionClick;

    public event EventHandler? SecondaryActionClick;

    public IReadOnlyList<HealthRow> SelectedRows => FileList.SelectedItems.OfType<HealthRow>().ToList();

    /// <summary>Selama pembersihan (di bagian mana pun), semua tombol dimatikan.</summary>
    public bool IsBusy
    {
        get => _busy;
        set
        {
            _busy = value;
            UpdateButton();
        }
    }

    /// <summary>
    /// Tombol hanya bisa dipakai kalau ada file yang tercentang (bawaan). False untuk tombol yang tidak bekerja pada
    /// daftarnya, misalnya "Check MusicBrainz" dan "Stop".
    /// </summary>
    public bool RequiresSelection
    {
        get => _requiresSelection;
        set
        {
            _requiresSelection = value;
            UpdateButton();
        }
    }

    /// <summary>Hasil scan: semua file langsung tercentang. Daftar kosong menampilkan <paramref name="emptyText"/>.</summary>
    public void Show(IReadOnlyList<HealthRow> rows, string summary, string emptyText)
    {
        FileList.ItemsSource = rows;
        FileList.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SummaryText.Text = rows.Count > 0 ? summary : emptyText;
        if (rows.Count > 0)
            FileList.SelectAll();
        UpdateButton();
    }

    /// <summary>Kosong menyembunyikan barisnya.</summary>
    public void ShowStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateButton()
    {
        ActionButton.IsEnabled = !_busy && (!_requiresSelection || FileList.SelectedItems.Count > 0);
        SecondaryButton.IsEnabled = !_busy;
    }

    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButton();

    private void Action_Click(object sender, RoutedEventArgs e) => ActionClick?.Invoke(this, EventArgs.Empty);

    private void Secondary_Click(object sender, RoutedEventArgs e) => SecondaryActionClick?.Invoke(this, EventArgs.Empty);
}
