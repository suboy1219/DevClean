using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DevClean.Models;
using DevClean.Views;

namespace DevClean.Services;

internal static class UiSelfTest
{
    public static int Run(TextWriter writer)
    {
        var application = System.Windows.Application.Current;
        ShutdownMode mode = application.ShutdownMode;
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        using var errors = new StringWriter();
        using var listener = new TextWriterTraceListener(errors);
        var bindingSource = PresentationTraceSources.DataBindingSource;
        SourceLevels level = bindingSource.Switch.Level;
        bindingSource.Switch.Level = SourceLevels.Error;
        bindingSource.Listeners.Add(listener);
        MainWindow? main = null;
        MigrationWindow? migration = null;
        try
        {
            main = new MainWindow();
            Layout(main, new Size(1200, 840));
            if (!Descendants((FrameworkElement)main.Content).OfType<Button>()
                    .Any(b => Equals(b.Content, "迁移到 D 盘") && b.IsEnabled))
                throw new IOException("Main window migration entry is missing or disabled.");
            writer.WriteLine("PASS: main window renders with enabled migration entry");

            migration = new MigrationWindow();
            var definition = new MigrationDefinition("preview", "迁移界面测试", @"C:\Preview\Source",
                "Only tests XAML binding and layout; no migration is invoked.", Array.Empty<string>());
            var item = new MigrationItem { Definition = definition, Target = @"D:\Preview\Target", SizeBytes = 3L * 1024 * 1024 * 1024,
                Status = "可迁移", CanMigrate = true };
            var list = (DataGrid)migration.FindName("CandidateList");
            list.ItemsSource = new[] { item };
            list.SelectedItem = item;
            Layout(migration, new Size(1072, 660));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            if (((Button)migration.FindName("MoveButton")).IsEnabled != true ||
                ((Button)migration.FindName("RestoreButton")).IsEnabled ||
                ((Button)migration.FindName("ReleaseButton")).IsEnabled)
                throw new IOException("Migration action enablement is incorrect.");
            if (list.ActualHeight < 80 || list.ActualWidth < 500) throw new IOException("Migration list has insufficient layout space.");
            if (errors.ToString().Length > 0) throw new IOException("WPF binding errors: " + errors);
            writer.WriteLine("PASS: migration dialog XAML, row bindings, layout and action enablement");
            writer.WriteLine("UI SELFTEST: PASS (no real migration performed)");
            return 0;
        }
        catch (Exception ex) { writer.WriteLine("UI SELFTEST: FAIL\n" + ex); return 1; }
        finally
        {
            migration?.Close();
            main?.Close();
            bindingSource.Listeners.Remove(listener);
            bindingSource.Switch.Level = level;
            application.ShutdownMode = mode;
        }
    }

    private static void Layout(Window window, Size size)
    {
        var content = (FrameworkElement)window.Content;
        content.Measure(size);
        content.Arrange(new Rect(size));
        content.UpdateLayout();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (DependencyObject nested in Descendants(child)) yield return nested;
        }
    }
}
