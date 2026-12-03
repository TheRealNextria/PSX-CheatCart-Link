namespace SharkLink.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args is ["-make-icon", var path])
        {
            IconMaker.Save(path);           // builds SharkLink.ico from Theme.PaintEmblem
            return;
        }
        if (args is ["-snapshot", var png])
        {
            // renders the main window to a PNG (used to check the look without hardware)
            using var form = new MainForm { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
            form.Show();
            Application.DoEvents();
            using var bmp = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
            bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            return;
        }
        Application.Run(new MainForm());
    }
}
