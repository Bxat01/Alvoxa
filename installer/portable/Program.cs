using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Alvoxa.Portable
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            var application = new Application
            {
                ShutdownMode = ShutdownMode.OnMainWindowClose
            };
            application.Run(new StartupWindow());
        }
    }

    internal sealed class StartupWindow : Window
    {
        private readonly TextBlock _status;
        private readonly ProgressBar _progress;

        public StartupWindow()
        {
            Title = "Alvoxa";
            Width = 440;
            Height = 210;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(18, 20, 27));
            Foreground = new SolidColorBrush(Color.FromRgb(240, 241, 245));

            var content = new StackPanel { Margin = new Thickness(28, 24, 28, 22) };
            var brand = new StackPanel { Orientation = Orientation.Horizontal };
            brand.Children.Add(new Image
            {
                Source = ReadImage(),
                Width = 44,
                Height = 44,
                Margin = new Thickness(0, 0, 13, 0)
            });
            brand.Children.Add(new TextBlock
            {
                Text = "ALVOXA",
                FontSize = 24,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(228, 184, 88)),
                VerticalAlignment = VerticalAlignment.Center
            });
            content.Children.Add(brand);
            content.Children.Add(new TextBlock
            {
                Text = "v0.0.4",
                Margin = new Thickness(0, 3, 0, 18),
                Foreground = new SolidColorBrush(Color.FromRgb(167, 171, 183))
            });
            content.Children.Add(new TextBlock
            {
                Text = "Copyright (C) 2026 Alvoxa",
                Margin = new Thickness(0, -12, 0, 8),
                FontSize = 10,
                Foreground = new SolidColorBrush(Color.FromRgb(167, 171, 183))
            });
            _status = new TextBlock { Text = "Preparing the application..." };
            content.Children.Add(_status);
            _progress = new ProgressBar
            {
                IsIndeterminate = true,
                Height = 5,
                Margin = new Thickness(0, 13, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(228, 184, 88))
            };
            content.Children.Add(_progress);
            Content = content;
            Loaded += OnLoaded;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                var appPath = await Task.Run(ExtractAndGetApplicationPath);
                _status.Text = "Starting Alvoxa from " + Path.GetDirectoryName(appPath);
                Process.Start(new ProcessStartInfo
                {
                    FileName = appPath,
                    WorkingDirectory = Path.GetDirectoryName(appPath),
                    UseShellExecute = true
                });
                Close();
            }
            catch (Exception ex)
            {
                _progress.IsIndeterminate = false;
                _status.Text = "Alvoxa could not be prepared.";
                MessageBox.Show(
                    this,
                    ex.Message,
                    "Alvoxa startup error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                Close();
            }
        }

        private static string ExtractAndGetApplicationPath()
        {
            var launcherFolder = Path.GetDirectoryName(
                Assembly.GetExecutingAssembly().Location);
            var portableRoot = Path.Combine(launcherFolder, "Alvoxa-Portable");
            try
            {
                return ExtractTo(portableRoot);
            }
            catch (UnauthorizedAccessException)
            {
                var fallbackRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs",
                    "Alvoxa",
                    "Portable");
                return ExtractTo(fallbackRoot);
            }
        }

        private static string ExtractTo(string root)
        {
            Directory.CreateDirectory(root);
            var applicationPath = Path.Combine(root, "Alvoxa.exe");

            using (var payload = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("Alvoxa.Portable.Payload.zip"))
            {
                if (payload == null)
                {
                    throw new InvalidOperationException("The application payload is missing.");
                }

                using (var buffer = new MemoryStream())
                {
                    payload.CopyTo(buffer);
                    var bytes = buffer.ToArray();
                    string fingerprint;
                    using (var sha = SHA256.Create())
                    {
                        fingerprint = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
                    }
                    var marker = Path.Combine(root, ".payload.sha256");
                    var enginePath = Path.Combine(root, "AlvoxaEngine.exe");
                    var webViewRuntimePath = Path.Combine(
                        root, "WebView2Runtime", "msedgewebview2.exe");
                    if (!File.Exists(applicationPath)
                        || !File.Exists(enginePath)
                        || !File.Exists(webViewRuntimePath)
                        || !File.Exists(marker)
                        || !string.Equals(File.ReadAllText(marker), fingerprint, StringComparison.Ordinal))
                    {
                        buffer.Position = 0;
                        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Read))
                        {
                            foreach (var entry in archive.Entries)
                            {
                                var destination = Path.GetFullPath(
                                    Path.Combine(root, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                                var prefix = root.TrimEnd(Path.DirectorySeparatorChar)
                                    + Path.DirectorySeparatorChar;
                                if (!destination.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                                {
                                    throw new InvalidDataException("The application payload contains an invalid path.");
                                }

                                var folder = Path.GetDirectoryName(destination);
                                if (!string.IsNullOrEmpty(folder))
                                {
                                    Directory.CreateDirectory(folder);
                                }
                                entry.ExtractToFile(destination, true);
                            }
                        }
                        File.WriteAllText(marker, fingerprint);
                    }
                }
            }

            var requiredFiles = new[]
            {
                applicationPath,
                Path.Combine(root, "AlvoxaEngine.exe"),
                Path.Combine(root, "Microsoft.Web.WebView2.Core.dll"),
                Path.Combine(root, "Microsoft.Web.WebView2.Wpf.dll"),
                Path.Combine(root, "WebView2Loader.dll"),
                Path.Combine(root, "Assets", "captcha.html"),
                Path.Combine(root, "WebView2Runtime", "msedgewebview2.exe")
            };
            foreach (var requiredFile in requiredFiles)
            {
                if (!File.Exists(requiredFile))
                {
                    throw new FileNotFoundException(
                        "The application package is incomplete: " + requiredFile);
                }
            }
            return applicationPath;
        }

        private static BitmapImage ReadImage()
        {
            using (var stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("Alvoxa.Portable.Mark.png"))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException("The application logo is missing.");
                }
                var image = new BitmapImage();
                image.BeginInit();
                image.StreamSource = stream;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }
    }
}
