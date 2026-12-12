using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using DevClean.Models;
using DevClean.Services;
using DevClean.Utilities;

namespace DevClean.Views;

public partial class MigrationWindow : Window
{
    private readonly MigrationService _service = new();
    private bool _busy;
    private MigrationItem? Selected => CandidateList.SelectedItem as MigrationItem;

    public MigrationWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        string? selectedId = Selected?.Definition.Id;
        SetBusy(true);
        try
        {
            var items = (await Task.Run(_service.Inspect))
                .Where(i => i.SizeBytes > 0 || i.CanMigrate || i.CanRestore || i.CanRelease)
                .OrderByDescending(i => i.SizeBytes).ToArray();
            CandidateList.ItemsSource = items;
            CandidateList.SelectedItem = items.FirstOrDefault(i => i.Definition.Id == selectedId) ?? items.FirstOrDefault();
            var available = items.Where(i => i.CanMigrate).ToArray();
            SummaryText.Text = $"可迁移 {available.Length} 项 · 约 {ByteFormat.Size(available.Sum(i => i.SizeBytes))}";
            string free;
            try { free = ByteFormat.Size(new DriveInfo(@"D:\").AvailableFreeSpace); }
            catch { free = "磁盘不可用"; }
            TargetText.Text = $"目标位置：{_service.TargetRoot} · D 盘可用 {free}";
            if (items.Length == 0) StatusText.Text = "没有检测到支持迁移的目录。系统目录、程序安装目录和个人文档不在迁移范围内。";
        }
        catch (Exception ex) { StatusText.Text = "检测失败：" + ex.Message; }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CandidateList.IsEnabled = !busy;
        RefreshButton.IsEnabled = !busy;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (MoveButton is null) return;
        MoveButton.IsEnabled = !_busy && Selected?.CanMigrate == true;
        RestoreButton.IsEnabled = !_busy && Selected?.CanRestore == true;
        ReleaseButton.IsEnabled = !_busy && Selected?.CanRelease == true;
        OpenButton.IsEnabled = !_busy && Selected is not null && Directory.Exists(Selected.Target);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();
    private async void OnRefresh(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task PerformAsync(string title, string confirmation,
        Func<MigrationDefinition, IProgress<string>, Task<string>> operation)
    {
        if (_busy || Selected is not { } item) return;
        if (MessageBox.Show(this, confirmation, title, MessageBoxButton.OKCancel, MessageBoxImage.Warning,
                MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        SetBusy(true);
        string message;
        bool succeeded = false;
        try
        {
            message = await operation(item.Definition, new Progress<string>(s => StatusText.Text = s));
            succeeded = true;
        }
        catch (Exception ex)
        {
            AppLog.Write($"MIGRATION error id={item.Definition.Id}: {ex}");
            message = "操作未完成：" + ex.Message + "\n\n现有数据与迁移记录已保留，可重新检测并使用“恢复 / 撤销”。";
        }
        finally { SetBusy(false); }
        await RefreshAsync();
        StatusText.Text = message;
        MessageBox.Show(this, message, title, MessageBoxButton.OK,
            succeeded ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private async void OnMigrate(object sender, RoutedEventArgs e)
    {
        if (Selected is not { CanMigrate: true } item) return;
        await PerformAsync("确认迁移目录",
            $"目录：{item.Name}\n大小约 {item.SizeText}\n\n原位置：{item.Source}\n目标：{item.Target}\n\n" +
            item.Description + "\n\n复制并逐文件校验后，原路径将继续访问 D 盘数据。C 盘原备份暂时保留，" +
            "检查工具正常后，再点击“释放原备份”回收空间。\n\n请保持 D 盘可用，操作期间不要启动相关程序。",
            (definition, progress) => _service.MigrateAsync(definition, progress));
    }

    private async void OnRelease(object sender, RoutedEventArgs e)
    {
        if (Selected is not { CanRelease: true } item) return;
        await PerformAsync("确认释放原备份",
            $"{item.Name}\n\n请确认工具已能正常运行。此操作会删除 C 盘保留的原始备份，" +
            "不会删除当前正在使用的数据。\n\n仍可从 D 盘当前数据恢复，但需要 C 盘有足够空间。",
            (definition, progress) => _service.ReleaseBackupAsync(definition, progress));
    }

    private async void OnRestore(object sender, RoutedEventArgs e)
    {
        if (Selected is not { CanRestore: true } item) return;
        await PerformAsync("确认恢复或撤销迁移",
            $"{item.Name}\n\n已迁移的目录将以 D 盘当前数据为准恢复到原位置；未完成的迁移将撤销。" +
            "\n\n请关闭相关程序。恢复需要 C 盘有足够空间；D 盘副本会保留供核对。",
            (definition, progress) => _service.RestoreAsync(definition, progress));
    }

    private void OnOpenTarget(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } item || !Directory.Exists(item.Target)) return;
        try
        {
            var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            info.ArgumentList.Add(item.Target);
            Process.Start(info);
        }
        catch (Exception ex) { StatusText.Text = "无法打开目录：" + ex.Message; }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_busy) return;
        e.Cancel = true;
        StatusText.Text = "操作正在进行，请等待完成后关闭窗口。";
    }
}
