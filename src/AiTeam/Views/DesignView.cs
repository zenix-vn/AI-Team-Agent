using System.Diagnostics;
using System.IO;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using AiTeam.Core;

namespace AiTeam.Views;

public partial class DesignView : UserControl
{
    public Design Request => new((DesignKind)Kind.SelectedIndex, Brief.Text.Trim(), Ratio.Text, ArtStyle.Text, Folder.Text);
    record Item(string Root, string File, string Source)
    {
        public override string ToString() => Source + "   ·   " + Path.GetFileName(File);
    }

    public DesignView()
    {
        InitializeComponent();
        Files.SelectionChanged += (_, _) => Guard(() =>
        {
            Preview.Source = null;
            Hint.Text = "Chọn một file để xem";
            if (Files.SelectedItem is not Item item) return;
            var path = Checked(item);
            Hint.Text = Path.GetExtension(path).ToLowerInvariant() is ".svg" or ".html"
                ? "Bấm Mở file để xem bằng ứng dụng mặc định." : "";
            if (Hint.Text == "") Preview.Source = Decode(path);
        });
        Open.Click += (_, _) => Launch(false);
        Reveal.Click += (_, _) => Launch(true);
    }

    string Checked(Item item) => Request.Files(item.Root).First(p => p == item.File);

    void Launch(bool folder) => Guard(() =>
    {
        if (Files.SelectedItem is not Item item) return;
        var path = Checked(item);
        Process.Start(new ProcessStartInfo(folder ? Path.GetDirectoryName(path)! : path) { UseShellExecute = true });
    });

    void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { Hint.Text = ex.Message; }
    }

    public void Refresh(string project, Workspace? pending)
    {
        Files.Items.Clear();
        Preview.Source = null;
        Hint.Text = "Chưa có thiết kế trong thư mục này.";
        Merge.IsEnabled = Reject.IsEnabled = pending != null;
        Guard(() =>
        {
            if (!Path.IsPathFullyQualified(project)) throw new IOException("Hãy chọn dự án.");
            void Add(string root, string label)
            {
                foreach (var path in Request.Files(root).OrderByDescending(File.GetLastWriteTimeUtc))
                    Files.Items.Add(new Item(root, path, label));
            }
            if (pending != null) Add(pending.WorkDir, "Bản sao");
            Add(project, "Dự án");
            Files.SelectedIndex = Files.Items.Count > 0 ? 0 : -1;
        });
    }

    public static BitmapImage Decode(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length > 64000000) throw new IOException("Ảnh quá lớn để xem trước.");
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        if ((long)width * height > 64000000 || width <= 0 || height <= 0)
            throw new IOException("Kích thước ảnh không hợp lệ hoặc quá lớn.");
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        if (width >= height) image.DecodePixelWidth = Math.Min(width, 1200);
        else image.DecodePixelHeight = Math.Min(height, 1200);
        image.EndInit();
        image.Freeze();
        return image;
    }
}
