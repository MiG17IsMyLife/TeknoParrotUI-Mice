using CefSharp;
using CefSharp.Wpf;
using MaterialDesignThemes.Wpf;
using Microsoft.Win32;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TeknoParrotUi.Common;
using TeknoParrotUi.Helpers;
using TeknoParrotUi.Views;
using Application = System.Windows.Application;
using System.IO.MemoryMappedFiles;
using System.Windows.Interop;

namespace TeknoParrotUi
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly About _about = new About();
        private readonly Library _library;
        private readonly Patreon _patron = new Patreon();
        private readonly AddGame _addGame;
        private bool _showingDialog;
        private bool _allowClose;
        private bool _cefInit = false;
        private HwndSource _source;
        private uint WM_PROTOCOLACTIVATION;

        public MainWindow()
        {
            InitializeComponent();
            var userWindowSize = new WindowSizeHelper();
            this.WindowStartupLocation = WindowStartupLocation.Manual;
            this.Height = userWindowSize.WindowHeight;
            this.Width = userWindowSize.WindowWidth;
            this.Top = userWindowSize.WindowTop;
            this.Left = userWindowSize.WindowLeft;
            this.Loaded += MainWindow_Loaded;

            Directory.CreateDirectory("Icons");
            _library = new Library(contentControl);
            _addGame = new AddGame(contentControl, _library);
            contentControl.Content = _library;
            Title = "TeknoParrot UI " + GameVersion.CurrentVersion;

            SaveCompleteSnackbar.VerticalAlignment = VerticalAlignment.Top;
            SaveCompleteSnackbar.HorizontalContentAlignment = HorizontalAlignment.Center;
            // 2 seconds
            SaveCompleteSnackbar.MessageQueue = new SnackbarMessageQueue(TimeSpan.FromMilliseconds(2000));
            UpdateTitleBar();
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            var windowInteropHelper = new WindowInteropHelper(this);
            _source = HwndSource.FromHwnd(windowInteropHelper.Handle);
            _source.AddHook(WndProc);

            // Register custom Windows message
            WM_PROTOCOLACTIVATION = Helpers.NativeMethods.RegisterWindowMessage("TeknoParrotUi_ProtocolActivation");
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Check if this is our custom message
            if (msg == WM_PROTOCOLACTIVATION)
            {
                try
                {
                    // Read the protocol URI from shared memory
                    using (var mmf = MemoryMappedFile.OpenExisting("TeknoParrotUi_Protocol_Data"))
                    {
                        using (var accessor = mmf.CreateViewAccessor())
                        {
                            int length = accessor.ReadInt32(0);
                            byte[] bytes = new byte[length];
                            accessor.ReadArray(4, bytes, 0, length);
                            string uri = System.Text.Encoding.Unicode.GetString(bytes);

                            // Process the protocol activation
                            var app = (App)Application.Current;
                            app.OAuthHelper.HandleCallback(uri);
                        }
                    }

                    handled = true;
                }
                catch (Exception ex)
                {
                    // Log error but continue
                    Debug.WriteLine($"Error handling protocol message: {ex.Message}");
                }
            }
            return IntPtr.Zero;
        }

        // Remember to remove the hook when closing
        protected override void OnClosed(EventArgs e)
        {
            _source?.RemoveHook(WndProc);
            base.OnClosed(e);
        }

        //this is a WIP, not working yet
        public void redistCheck()
        {
            if (MessageBox.Show(TeknoParrotUi.Properties.Resources.MainMissingRedistributables, TeknoParrotUi.Properties.Resources.MainMissingRedistributablesTitle, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.No)
            {
                Debug.WriteLine("user chose no, not gonna download them");
            }
            else
            {
                Debug.WriteLine("user chose yes, AAAAAAAAAA");


            }
        }

        public void ShowMessage(string message)
        {
            SaveCompleteSnackbar.MessageQueue.Enqueue(message);
        }

        /// <summary>
        /// Loads the about screen
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void BtnAbout(object sender, RoutedEventArgs e)
        {
            _about.UpdateVersions();
            contentControl.Content = _about;
        }

        /// <summary>
        /// Loads the library screen
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void BtnLibrary(object sender, RoutedEventArgs e)
        {
            UpdateTitleBar();
            contentControl.Content = _library;
        }

        /// <summary>
        /// Shuts down the Discord integration then quits the program, terminating any threads that may still be running.
        /// </summary>
        public static void SafeExit()
        {
            try
            {
                Cef.Shutdown();
            }
            catch
            {
                // do nothing. this might happen if the TPO window hasnt been opened, so not an issue
            }

            if (Lazydata.ParrotData.UseDiscordRPC)
                DiscordRPC.Shutdown();

            Application.Current.Shutdown();
        }

        /// <summary>
        /// Loads the settings screen.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void BtnSettings(object sender, RoutedEventArgs e)
        {
            //_settingsWindow.ShowDialog();
            var settings = new UserControls.SettingsControl(contentControl, _library);
            contentControl.Content = settings;
        }

        StackPanel ConfirmExit()
        {
            var txt1 = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(App.IsPatreon() ? (Lazydata.ParrotData.UiDarkMode ? "#FFFFFF" : "#303030") : "#303030")),
                Margin = new Thickness(4),
                TextWrapping = TextWrapping.WrapWithOverflow,
                FontSize = 18,
                Text = TeknoParrotUi.Properties.Resources.MainAreYouSure
            };

            var dck = new DockPanel();
            dck.Children.Add(new Button()
            {
                Style = Application.Current.FindResource("MaterialDesignFlatButton") as Style,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(App.IsPatreon() ? (Lazydata.ParrotData.UiDarkMode ? "#FFFFFF" : "#303030") : "#303030")),
                Width = 115,
                Height = 30,
                Margin = new Thickness(5),
                Command = DialogHost.CloseDialogCommand,
                CommandParameter = true,
                Content = TeknoParrotUi.Properties.Resources.Yes
            });
            dck.Children.Add(new Button()
            {
                Style = Application.Current.FindResource("MaterialDesignFlatButton") as Style,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(App.IsPatreon() ? (Lazydata.ParrotData.UiDarkMode ? "#FFFFFF" : "#303030") : "#303030")),
                Width = 115,
                Height = 30,
                Margin = new Thickness(5),
                Command = DialogHost.CloseDialogCommand,
                CommandParameter = false,
                Content = TeknoParrotUi.Properties.Resources.No
            });

            var stk = new StackPanel
            {
                Width = 250,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(App.IsPatreon() ? (Lazydata.ParrotData.UiDarkMode ? "#303030" : "#FFFFFF") : "#FFFFFF"))
            };
            stk.Children.Add(txt1);
            stk.Children.Add(dck);
            return stk;
        }

        /// <summary>
        /// If the window is being closed, prompts whether the user really wants to do that so it can safely shut down
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private async void Window_Closing(object sender, CancelEventArgs e)
        {
            //If the user has elected to allow the close, simply let the closing event happen.
            if (_allowClose) return;

            //NB: Because we are making an async call we need to cancel the closing event
            e.Cancel = true;

            //we are already showing the dialog, ignore
            if (_showingDialog) return;

            if (Lazydata.ParrotData.ConfirmExit)
            {
                //Set flag indicating that the dialog is being shown
                _showingDialog = true;
                var result = await DialogHost.Show(ConfirmExit());
                _showingDialog = false;
                //The result returned will come form the button's CommandParameter.
                //If the user clicked "Yes" set the _AllowClose flag, and re-trigger the window Close.
                if (!(result is bool boolResult) || !boolResult) return;
            }

            var windowSize = new WindowSizeHelper
            {
                WindowHeight = this.Height,
                WindowWidth = this.Width,
                WindowTop = this.Top,
                WindowLeft = this.Left
            };
            windowSize.Save();

            _allowClose = true;
            _library.Joystick.StopListening();
            SafeExit();
        }

        /// <summary>
        /// Same as window_closed except on the quit button
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private async void BtnQuit(object sender, RoutedEventArgs e)
        {
            //If the user has elected to allow the close, simply let the closing event happen.
            if (_allowClose || _showingDialog) return;

            if (Lazydata.ParrotData.ConfirmExit)
            {
                //Set flag indicating that the dialog is being shown
                _showingDialog = true;
                var result = await DialogHost.Show(ConfirmExit());
                _showingDialog = false;
                //The result returned will come form the button's CommandParameter.
                //If the user clicked "Yes" set the _AllowClose flag, and re-trigger the window Close.
                if (!(result is bool boolResult) || !boolResult) return;
            }

            var windowSize = new WindowSizeHelper
            {
                WindowHeight = this.Height,
                WindowWidth = this.Width,
                WindowTop = this.Top,
                WindowLeft = this.Left
            };
            windowSize.Save();

            _allowClose = true;
            _library.Joystick.StopListening();
            SafeExit();
        }

        /// <summary>
        /// When the window is loaded, DiscordRPC is set.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (!Lazydata.ParrotData.FirstTimeSetupComplete)
            {
                Lazydata.ParrotData.FirstTimeSetupComplete = true;
                JoystickHelper.Serialize();
            }

            if (!Directory.Exists(".\\Metadata"))
            {
                Directory.CreateDirectory(".\\Metadata");
                if (!Directory.Exists(".\\Metadata"))
                {
                    throw new Exception(TeknoParrotUi.Properties.Resources.MainUnableToCreateMetadataFolder);
                }
            }

            if (Lazydata.ParrotData.UseDiscordRPC)
                DiscordRPC.UpdatePresence(new DiscordRPC.RichPresence
                {
                    details = TeknoParrotUi.Properties.Resources.MainMenuDiscordStatus,
                    largeImageKey = "teknoparrot",
                });
        }

        /// <summary>
        /// Loads the AddGame screen
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void BtnAddGame(object sender, RoutedEventArgs e)
        {
            UpdateTitleBar();
            contentControl.Content = _addGame;
        }

        /// <summary>
        /// Loads the patreon screen
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void BtnPatreon(object sender, RoutedEventArgs e)
        {
            UpdateTitleBar();
            contentControl.Content = _patron;
        }

        public void BtnTPOnline2(object sender, RoutedEventArgs e)
        {
            InitCEF();
            UserLogin UserLogin = new UserLogin();
            contentControl.Content = UserLogin;
        }

        private void BtnLogin(object sender, RoutedEventArgs e)
        {
            AccountPage AccountPage = new AccountPage();
            contentControl.Content = AccountPage;
        }

        private void ColorZone_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (WindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
            }

            if (e.ChangedButton == MouseButton.Left)
                DragMove();
        }

        private void BtnMinimize(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void BtnDebug(object sender, RoutedEventArgs e)
        {
            ModMenu mm = new ModMenu(contentControl, _library);
            contentControl.Content = mm;
        }

        private void BtnTroubleshooting(object sender, RoutedEventArgs e)
        {
            Troubleshooting troubleshooting = new Troubleshooting();
            contentControl.Content = troubleshooting;
        }

        private void InitCEF()
        {
            if (!_cefInit)
            {
                var settings = new CefSettings();

                //// Increase the log severity so CEF outputs detailed information, useful for debugging
                //settings.LogSeverity = LogSeverity.Verbose;
                //// By default CEF uses an in memory cache, to save cached data e.g. to persist cookies you need to specify a cache path
                //// NOTE: The executing user must have sufficient privileges to write to this folder.
                //settings.CachePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CefSharp\\Cache");
                settings.CachePath = Path.Combine(Directory.GetCurrentDirectory(), "libs\\CefSharp\\Cache");
                //settings.RootCachePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CefSharp\\Cache");
                settings.BrowserSubprocessPath =
                    Path.Combine(Directory.GetCurrentDirectory(), "libs\\CefSharp\\CefSharp.BrowserSubprocess.exe");
                settings.LocalesDirPath = Path.Combine(Directory.GetCurrentDirectory(), "libs\\CefSharp\\locales");
                settings.ResourcesDirPath = Path.Combine(Directory.GetCurrentDirectory(), "libs\\CefSharp\\");
                //settings.CefCommandLineArgs.Add("disable-gpu", "1");
                settings.LogFile = Path.Combine(Directory.GetCurrentDirectory(), "libs\\CefSharp\\debug.log");
                //settings.CefCommandLineArgs.Add("disable-gpu-compositing", "1");

                //settings.CefCommandLineArgs.Add("disable-gpu-vsync", "1");

                //settings.CefCommandLineArgs.Add("disable-software-rasterizer", "1");
                //settings.DisableGpuAcceleration();
                Cef.Initialize(settings, performDependencyCheck: true, browserProcessHandler: null);
                _cefInit = true;
            }
        }

        public string GetPatreonString()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\TeknoGods\TeknoParrot"))
            {
                var isPatron = key != null && key.GetValue("PatreonSerialKey") != null;

                if (isPatron)
                {
                    return TeknoParrotUi.Properties.Resources.MainPatreonSubscribed;
                }
                else
                {
                    return TeknoParrotUi.Properties.Resources.MainSupportDevelopment;
                }

            }
        }

        public void UpdateTitleBar()
        {
            TitleName.Text = "TeknoParrot UI " + GetPatreonString() + " " + GameVersion.CurrentVersion;
        }

        private void BtnDownloadMissingIcons(object sender, RoutedEventArgs e)
        {
            if (MessageBoxHelper.WarningYesNo(TeknoParrotUi.Properties.Resources.LibraryDownloadAllIcons))
            {
                try
                {
                    var icons = new DownloadWindow("https://github.com/teknogods/TeknoParrotUIThumbnails/archive/master.zip", TeknoParrotUi.Properties.Resources.MainTeknoParrotIconsTitle, true);
                    icons.Closed += (x, x2) =>
                    {
                        if (icons.data == null)
                            return;
                        using (var memoryStream = new MemoryStream(icons.data))
                        using (var zip = new ZipArchive(memoryStream, ZipArchiveMode.Read))
                        {
                            foreach (var entry in zip.Entries)
                            {
                                //remove TeknoParrotUIThumbnails-master/
                                var name = entry.FullName.Substring(entry.FullName.IndexOf('/') + 1);
                                if (string.IsNullOrEmpty(name)) continue;

                                if (File.Exists(name))
                                {
                                    Debug.WriteLine(string.Format(TeknoParrotUi.Properties.Resources.MainSkippingExistingIcon, name));
                                    continue;
                                }

                                // skip readme and folder entries
                                if (name == "README.md" || name.EndsWith("/"))
                                    continue;

                                Debug.WriteLine(string.Format(TeknoParrotUi.Properties.Resources.MainExtractingIcon, name));

                                try
                                {
                                    using (var entryStream = entry.Open())
                                    using (var dll = File.Create(name))
                                    {
                                        entryStream.CopyTo(dll);
                                    }
                                }
                                catch
                                {
                                    // ignore..?
                                }
                            }
                        }
                    };
                    icons.Show();
                }
                catch
                {
                    // ignored
                }
            }
        }

        private void BtnRomScanner(object sender, RoutedEventArgs e)
        {
            GameScanner gameScanner = new GameScanner(_library, contentControl);
            contentControl.Content = gameScanner;
        }
    }
}
