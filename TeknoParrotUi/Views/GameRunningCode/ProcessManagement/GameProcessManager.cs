using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using TeknoParrotUi.Common;
using TeknoParrotUi.Helpers;
using DiDirectInput = SharpDX.DirectInput.DirectInput;
using JoystickOffset = SharpDX.DirectInput.JoystickOffset;

namespace TeknoParrotUi.Views.GameRunningCode.ProcessManagement
{
    internal class GameProcessManager
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]

        static extern bool AllocConsole();
        [DllImport("kernel32.dll")]
        static extern bool SetConsoleTitle(string lpConsoleTitle);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool FreeConsole();
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("kernel32.dll")]
        static extern IntPtr GetConsoleWindow();
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AttachConsole(uint dwProcessId);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
        private const int SW_SHOWMINIMIZED = 2;
        private const int SW_MINIMIZE = 6;

        private readonly GameRunning _gameRunning;
        private readonly GameProfile _gameProfile;
        private readonly string _gameLocation;
        private readonly string _gameLocation2;
        private readonly bool _twoExes;
        private readonly bool _secondExeFirst;
        private readonly string _secondExeArguments;
        private readonly bool _isTest;
        private readonly Library _library;
        private bool _exitHotkeyWasPressed;
        private bool _exitHotkeyQuitRequested;

        private const string GenericLinuxLoaderKeychipSerial = "AAJE-01A99999999";
        private const string InitialD4ExportKeychipSerial = "AAGX-01A99999999";
        private const int DirectInputButtonBaseOffset = 48;
        private const int DirectInputButtonCount = 128;


        public GameProcessManager(GameRunning gameRunning, GameProfile gameProfile, string gameLocation, string gameLocation2,
            bool twoExes, bool secondExeFirst, string secondExeArguments, bool isTest, Library library)
        {
            _gameRunning = gameRunning;
            _gameProfile = gameProfile;
            _gameLocation = gameLocation;
            _gameLocation2 = gameLocation2;
            _twoExes = twoExes;
            _secondExeFirst = secondExeFirst;
            _secondExeArguments = secondExeArguments;
            _isTest = isTest;
            _library = library;
        }

        private bool IsInitialD4ExportProfile()
        {
            var profileName = _gameProfile?.ProfileName;

            if (string.IsNullOrWhiteSpace(profileName) && !string.IsNullOrWhiteSpace(_gameProfile?.FileName))
                profileName = Path.GetFileNameWithoutExtension(_gameProfile.FileName);

            return string.Equals(profileName, "ID4Exp", StringComparison.OrdinalIgnoreCase);
        }

        private static int ParseVirtualKey(string value, int fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
                return fallback;

            var text = value.Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                text = text.Substring(2);

            return int.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out var key)
                ? key
                : fallback;
        }

        private bool IsExitHotkeyPressed()
        {
            var exitKey = ParseVirtualKey(Lazydata.ParrotData?.ExitGameKey, 0x1B);
            if (exitKey <= 0)
                return false;

            var pressed = (GetAsyncKeyState(exitKey) & 0x8000) != 0;
            if (!pressed)
            {
                _exitHotkeyWasPressed = false;
                return false;
            }

            if (_exitHotkeyWasPressed)
                return false;

            _exitHotkeyWasPressed = true;
            return true;
        }

        private bool IsForceQuitRequested()
        {
            if (_gameRunning.ForceQuitRequested)
                return true;

            if (!IsExitHotkeyPressed())
                return false;

            _exitHotkeyQuitRequested = true;
            _gameRunning.RequestForceQuit();
            return true;
        }

        private void CompleteGameRun(System.Windows.Controls.TextBox textBoxConsole, bool showForceQuitWarning)
        {
            textBoxConsole.Dispatcher.Invoke(delegate
            {
                _gameRunning.gameRunning.Content = Properties.Resources.GameRunningGameStopped;
                _gameRunning.progressBar.IsIndeterminate = false;

                var mainWindow = Application.Current.Windows.OfType<MainWindow>().SingleOrDefault();
                if (mainWindow != null)
                {
                    mainWindow.menuButton.IsEnabled = true;
                    mainWindow.contentControl.Content = _library;
                }

                if (showForceQuitWarning)
                    MessageBoxHelper.WarningOK(Properties.Resources.GameRunningCheckTaskMgr);
            });
        }

        private static void TryKillProcess(Process process)
        {
            try
            {
                if (process != null && !process.HasExited)
                    process.Kill();
            }
            catch
            {
                // The process may already be exiting or owned by another wrapper.
            }
        }

        private sealed class MiceToolsSidecarProcess
        {
            public MiceToolsSidecarProcess(Process process, string executablePath)
            {
                Process = process;
                ExecutablePath = executablePath;
            }

            public Process Process { get; }
            public string ExecutablePath { get; }
        }

        private string GetMiceTextValue(string fieldName, string fallback)
        {
            var value = _gameProfile.ConfigValues?.FirstOrDefault(x => x.FieldName == fieldName)?.FieldValue;
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }

        private string GetMiceTextValue(IEnumerable<string> fieldNames, string fallback)
        {
            if (fieldNames == null)
                return fallback;

            foreach (var fieldName in fieldNames)
            {
                var value = _gameProfile.ConfigValues?.FirstOrDefault(x => x.FieldName == fieldName)?.FieldValue;
                if (!string.IsNullOrWhiteSpace(value))
                    return value;
            }

            return fallback;
        }

        private bool GetMiceBoolValue(string fieldName, bool fallback)
        {
            var value = _gameProfile.ConfigValues?.FirstOrDefault(x => x.FieldName == fieldName)?.FieldValue;
            if (string.IsNullOrWhiteSpace(value))
                return fallback;

            if (value == "1")
                return true;

            if (value == "0")
                return false;

            return bool.TryParse(value, out var parsed) ? parsed : fallback;
        }

        private int GetMiceIntValue(string fieldName, int fallback)
        {
            var value = _gameProfile.ConfigValues?.FirstOrDefault(x => x.FieldName == fieldName)?.FieldValue;
            if (int.TryParse(value, out var parsed))
                return parsed;

            if (double.TryParse(value, out var parsedDouble))
                return (int)Math.Round(parsedDouble);

            return fallback;
        }

        private int GetMicePlatformValue()
        {
            if (_gameProfile.EmulationProfile == EmulationProfile.MiceInitialD)
                return 1;

            var platform = GetMiceTextValue("Platform", "RingEdge2").Trim();

            if (platform.Equals("RingWide", StringComparison.OrdinalIgnoreCase) || platform == "0")
                return 0;

            if (platform.Equals("RingEdge", StringComparison.OrdinalIgnoreCase) || platform.Equals("RingEdge1", StringComparison.OrdinalIgnoreCase) || platform == "1")
                return 1;

            return 2;
        }

        private bool IsMiceInitialDChineseProfile()
        {
            if (_gameProfile.EmulationProfile != EmulationProfile.MiceInitialD)
                return false;

            return (_gameProfile.ProfileName?.IndexOf("CHN", StringComparison.OrdinalIgnoreCase) >= 0) ||
                   (_gameProfile.GameNameInternal?.IndexOf("CHN", StringComparison.OrdinalIgnoreCase) >= 0) ||
                   (_gameProfile.ExecutableName?.IndexOf("SBWV", StringComparison.OrdinalIgnoreCase) >= 0) ||
                   (_gameProfile.ExecutableName?.IndexOf("SBYY", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private int GetMiceRegionValue()
        {
            var region = _gameProfile.EmulationProfile == EmulationProfile.MiceInitialD
                ? GetMiceTextValue(new[] { "Region", "InternalRegion" }, IsMiceInitialDChineseProfile() ? "CHN" : "JPN").Trim()
                : GetMiceTextValue(new[] { "Region", "InternalRegion" }, "JPN").Trim();

            if (region.Equals("USA", StringComparison.OrdinalIgnoreCase) || region == "2")
                return 2;

            if (region.Equals("EXP", StringComparison.OrdinalIgnoreCase) || region.Equals("EXPORT", StringComparison.OrdinalIgnoreCase) || region == "4")
                return 4;

            if (region.Equals("CHN", StringComparison.OrdinalIgnoreCase) || region.Equals("CHINA", StringComparison.OrdinalIgnoreCase) || region == "8")
                return 8;

            return 1;
        }

        private string GetMiceInputMode()
        {
            var inputApi = GetMiceTextValue("Input API", "XInput");
            return inputApi.Equals("DirectInput", StringComparison.OrdinalIgnoreCase) ? "dinput" : "xinput";
        }

        private static string MiceBool(bool value)
        {
            return value ? "true" : "false";
        }

        private static string GetDefaultMiceInitialDPcbSerial(string gameExeName)
        {
            if (gameExeName?.IndexOf("SBWV", StringComparison.OrdinalIgnoreCase) >= 0)
                return "AALE-01A55421530";

            if (gameExeName?.IndexOf("SBYY", StringComparison.OrdinalIgnoreCase) >= 0)
                return "AALE-01A30305827";

            if (gameExeName?.IndexOf("InitialD6", StringComparison.OrdinalIgnoreCase) >= 0)
                return "AALE-01A19532341";

            return "MA4W-R4577058800";
        }

        private static string GetDefaultMiceInitialDKeychipSerial(string gameExeName)
        {
            if (gameExeName?.IndexOf("SBWV", StringComparison.OrdinalIgnoreCase) >= 0 ||
                gameExeName?.IndexOf("SBYY", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "A72E-01A88888888";
            }

            if (gameExeName?.IndexOf("InitialD6", StringComparison.OrdinalIgnoreCase) >= 0)
                return "A72E-01A88888888";

            if (gameExeName?.IndexOf("InitialD7", StringComparison.OrdinalIgnoreCase) >= 0)
                return "MV9B-HY174195000";

            return "A72E-01D89421234";
        }

        private IEnumerable<JoystickButtons> GetMiceJoystickButtons()
        {
            return _gameProfile.JoystickButtons ?? Enumerable.Empty<JoystickButtons>();
        }

        private JoystickButtons GetMiceJoystickButton(string buttonName, InputMapping inputMapping)
        {
            var buttons = GetMiceJoystickButtons();
            return buttons.FirstOrDefault(x => string.Equals(x.ButtonName, buttonName, StringComparison.OrdinalIgnoreCase)) ??
                   buttons.FirstOrDefault(x => x.InputMapping == inputMapping);
        }

        private JoystickButtons GetMiceJoystickAxis(string buttonName, AnalogType analogType, InputMapping inputMapping)
        {
            var buttons = GetMiceJoystickButtons();
            return buttons.FirstOrDefault(x => string.Equals(x.ButtonName, buttonName, StringComparison.OrdinalIgnoreCase)) ??
                   buttons.FirstOrDefault(x => x.AnalogType == analogType) ??
                   buttons.FirstOrDefault(x => x.InputMapping == inputMapping);
        }

        private int GetMiceDirectInputButtonValue(string buttonName, InputMapping inputMapping, int fallback)
        {
            var input = GetMiceJoystickButton(buttonName, inputMapping)?.DirectInputButton;
            if (input == null || input.IsAxis)
                return fallback;

            var buttonNumber = input.Button - DirectInputButtonBaseOffset + 1;
            return buttonNumber >= 1 && buttonNumber <= DirectInputButtonCount ? buttonNumber : fallback;
        }

        private string GetMiceDirectInputAxisValue(string buttonName, AnalogType analogType, InputMapping inputMapping, string fallback)
        {
            var axis = GetMiceDirectInputAxisName(GetMiceJoystickAxis(buttonName, analogType, inputMapping)?.DirectInputButton);
            return string.IsNullOrWhiteSpace(axis) ? fallback : axis;
        }

        private bool GetMiceDirectInputAxisReverse(string buttonName, AnalogType analogType, InputMapping inputMapping, bool fallback)
        {
            var input = GetMiceJoystickAxis(buttonName, analogType, inputMapping)?.DirectInputButton;
            if (input == null || !input.IsAxis)
                return fallback;

            var reverse = !input.IsAxisMinus;

            // Honour the global Reverse Axis settings, matching what
            // HandleGasBrakeForJvs does for natively emulated games.
            if (analogType == AnalogType.Gas && Lazydata.ParrotData.ReverseAxisGas)
                reverse = !reverse;
            if (analogType == AnalogType.Brake && Lazydata.ParrotData.ReverseAxisBrake)
                reverse = !reverse;

            return reverse;
        }

        private int GetMiceXInputControllerIndex(params JoystickButtons[] buttons)
        {
            var input = buttons
                .Select(x => x?.XInputButton)
                .FirstOrDefault(x => x != null);

            if (input == null)
                return 0;

            return input.XInputIndex >= 0 && input.XInputIndex <= 3 ? input.XInputIndex : 0;
        }

        private string GetMiceXInputButtonValue(string buttonName, InputMapping inputMapping, string fallback)
        {
            return GetMiceXInputControlName(GetMiceJoystickButton(buttonName, inputMapping)?.XInputButton, fallback);
        }

        private string GetMiceXInputAxisValue(string buttonName, AnalogType analogType, InputMapping inputMapping, string fallback)
        {
            return GetMiceXInputControlName(GetMiceJoystickAxis(buttonName, analogType, inputMapping)?.XInputButton, fallback);
        }

        private int GetLinuxLoaderXInputButtonValue(string buttonName, InputMapping inputMapping, int fallback)
        {
            return GetLinuxLoaderXInputButtonMask(GetMiceJoystickButton(buttonName, inputMapping)?.XInputButton, fallback);
        }

        private string GetLinuxLoaderXInputAxisValue(string buttonName, AnalogType analogType, InputMapping inputMapping, string fallback)
        {
            return GetLinuxLoaderXInputAxisName(GetMiceJoystickAxis(buttonName, analogType, inputMapping)?.XInputButton, fallback);
        }

        private bool GetLinuxLoaderXInputAxisReverse(string buttonName, AnalogType analogType, InputMapping inputMapping, bool fallback)
        {
            var input = GetMiceJoystickAxis(buttonName, analogType, inputMapping)?.XInputButton;
            if (input == null)
                return fallback;

            var reverse = input.IsAxisMinus;

            // Honour the global Reverse Axis settings, matching what
            // HandleGasBrakeForJvs does for natively emulated games.
            if (analogType == AnalogType.Gas && Lazydata.ParrotData.ReverseAxisGas)
                reverse = !reverse;
            if (analogType == AnalogType.Brake && Lazydata.ParrotData.ReverseAxisBrake)
                reverse = !reverse;

            return reverse;
        }

        private static string GetMiceXInputControlName(XInputButton input, string fallback)
        {
            if (input == null)
                return fallback;

            if (input.IsLeftTrigger)
                return "LeftTrigger";
            if (input.IsRightTrigger)
                return "RightTrigger";
            if (input.IsLeftThumbX)
                return "LeftThumbX" + (input.IsAxisMinus ? "-" : "+");
            if (input.IsLeftThumbY)
                return "LeftThumbY" + (input.IsAxisMinus ? "-" : "+");
            if (input.IsRightThumbX)
                return "RightThumbX" + (input.IsAxisMinus ? "-" : "+");
            if (input.IsRightThumbY)
                return "RightThumbY" + (input.IsAxisMinus ? "-" : "+");

            if (!input.IsButton)
                return fallback;

            switch (unchecked((ushort)input.ButtonCode))
            {
                case 0x0001:
                    return "DPadUp";
                case 0x0002:
                    return "DPadDown";
                case 0x0004:
                    return "DPadLeft";
                case 0x0008:
                    return "DPadRight";
                case 0x0010:
                    return "Start";
                case 0x0020:
                    return "Back";
                case 0x0040:
                    return "LeftThumb";
                case 0x0080:
                    return "RightThumb";
                case 0x0100:
                    return "LeftShoulder";
                case 0x0200:
                    return "RightShoulder";
                case 0x1000:
                    return "A";
                case 0x2000:
                    return "B";
                case 0x4000:
                    return "X";
                case 0x8000:
                    return "Y";
                default:
                    return fallback;
            }
        }

        private static int GetLinuxLoaderXInputButtonMask(XInputButton input, int fallback)
        {
            if (input == null || !input.IsButton)
                return fallback;

            switch (unchecked((ushort)input.ButtonCode))
            {
                case 0x0001:
                    return 1;
                case 0x0002:
                    return 2;
                case 0x0004:
                    return 4;
                case 0x0008:
                    return 8;
                case 0x0010:
                    return 16;
                case 0x0020:
                    return 32;
                case 0x0040:
                    return 64;
                case 0x0080:
                    return 128;
                case 0x0100:
                    return 256;
                case 0x0200:
                    return 512;
                case 0x1000:
                    return 4096;
                case 0x2000:
                    return 8192;
                case 0x4000:
                    return 16384;
                case 0x8000:
                    return 32768;
                default:
                    return fallback;
            }
        }

        private static string GetLinuxLoaderXInputAxisName(XInputButton input, string fallback)
        {
            if (input == null)
                return fallback;

            if (input.IsLeftTrigger)
                return "LT";
            if (input.IsRightTrigger)
                return "RT";
            if (input.IsLeftThumbX)
                return "LX";
            if (input.IsLeftThumbY)
                return "LY";
            if (input.IsRightThumbX)
                return "RX";
            if (input.IsRightThumbY)
                return "RY";

            return fallback;
        }

        private static string GetMiceDirectInputAxisName(JoystickButton input)
        {
            if (input == null || !input.IsAxis)
                return null;

            switch ((JoystickOffset)input.Button)
            {
                case JoystickOffset.X:
                    return "X";
                case JoystickOffset.Y:
                    return "Y";
                case JoystickOffset.Z:
                    return "Z";
                case JoystickOffset.RotationX:
                    return "RX";
                case JoystickOffset.RotationY:
                    return "RY";
                case JoystickOffset.RotationZ:
                    return "RZ";
                case JoystickOffset.Sliders0:
                    return "U";
                case JoystickOffset.Sliders1:
                    return "V";
                default:
                    return null;
            }
        }

        private string GetMiceDirectInputDeviceName(params JoystickButtons[] buttons)
        {
            var guid = buttons
                .Select(x => x?.DirectInputButton?.JoystickGuid ?? Guid.Empty)
                .FirstOrDefault(x => x != Guid.Empty);

            if (guid == Guid.Empty)
                return string.Empty;

            try
            {
                using (var directInput = new DiDirectInput())
                {
                    var device = directInput.GetDevices().FirstOrDefault(x => x.InstanceGuid == guid);
                    if (device == null)
                        return string.Empty;

                    return string.IsNullOrWhiteSpace(device.ProductName) ? device.InstanceName : device.ProductName;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private bool GetMiceDirectInputAxisIsMinus(string buttonName, AnalogType analogType, InputMapping inputMapping, bool fallback)
        {
            var input = GetMiceJoystickAxis(buttonName, analogType, inputMapping)?.DirectInputButton;
            if (input == null || !input.IsAxis)
                return fallback;

            return input.IsAxisMinus;
        }

        private int GetLinuxLoaderRegionValue()
        {
            if (IsInitialD4ExportProfile())
            {
                var keychipRegion = GetMiceTextValue(new[] { "Keychip Region", "Region", "InternalRegion" }, "USA").Trim();

                if (keychipRegion.Equals("EXP", StringComparison.OrdinalIgnoreCase) ||
                    keychipRegion.Equals("EXPORT", StringComparison.OrdinalIgnoreCase) ||
                    keychipRegion == "2")
                {
                    return 2;
                }

                return 1;
            }

            var region = GetMiceTextValue(new[] { "Region", "InternalRegion" }, "JPN").Trim();

            if (region.Equals("USA", StringComparison.OrdinalIgnoreCase) || region == "1")
                return 1;

            if (region.Equals("EXP", StringComparison.OrdinalIgnoreCase) ||
                region.Equals("EXPORT", StringComparison.OrdinalIgnoreCase) ||
                region.Equals("CHN", StringComparison.OrdinalIgnoreCase) ||
                region.Equals("CHINA", StringComparison.OrdinalIgnoreCase) ||
                region == "2")
            {
                return 2;
            }

            return 0;
        }

        private int GetLinuxLoaderInputModeValue()
        {
            var inputApi = GetMiceTextValue("Input API", "DirectInput");
            return inputApi.Equals("XInput", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
        }

        private string GetLinuxLoaderKeychipSerialValue()
        {
            var keychip = GetMiceTextValue(
                new[] { "keychip_serial", "KeychipSerial" },
                IsInitialD4ExportProfile() ? InitialD4ExportKeychipSerial : GenericLinuxLoaderKeychipSerial);

            if (IsInitialD4ExportProfile() && string.Equals(keychip, GenericLinuxLoaderKeychipSerial, StringComparison.OrdinalIgnoreCase))
                return InitialD4ExportKeychipSerial;

            return keychip;
        }

        private static void AppendMiceToolsSidecarOutput(System.Windows.Controls.TextBox textBoxConsole, string processLabel, string data)
        {
            if (string.IsNullOrEmpty(data))
                return;

            Console.WriteLine($"[{processLabel}] {data}");

            try
            {
                textBoxConsole?.Dispatcher.Invoke(
                    () => textBoxConsole.AppendText($"\n[{processLabel}] {data}"),
                    DispatcherPriority.Background);
            }
            catch
            {
                Console.WriteLine($"Ignoring {processLabel} console dispatcher exception.");
            }
        }

        private MiceToolsSidecarProcess StartMiceToolsSidecarProcess(string loaderExe, string gameDir, string executableName, string extraArguments, string processLabel, System.Windows.Controls.TextBox textBoxConsole)
        {
            if (string.IsNullOrWhiteSpace(executableName))
                return null;

            var executablePath = Path.IsPathRooted(executableName)
                ? executableName
                : Path.Combine(gameDir, executableName);

            if (!File.Exists(executablePath))
            {
                AppendMiceToolsSidecarOutput(textBoxConsole, processLabel, $"MiceTools {processLabel} not found: {executablePath}");
                return null;
            }

            var loaderPath = Path.GetFullPath(loaderExe);
            var executableArgument = Path.IsPathRooted(executableName) ? executablePath : executableName;
            var arguments = new List<string>
            {
                "-b",
                $"\"{executableArgument}\""
            };

            if (!string.IsNullOrWhiteSpace(extraArguments))
                arguments.Add(extraArguments);

            var startInfo = new ProcessStartInfo(loaderPath, string.Join(" ", arguments))
            {
                UseShellExecute = false,
                WorkingDirectory = gameDir,
                CreateNoWindow = false,
                WindowStyle = ProcessWindowStyle.Normal
            };

            try
            {
                var process = new Process
                {
                    StartInfo = startInfo,
                    EnableRaisingEvents = true
                };

                process.Start();

                AppendMiceToolsSidecarOutput(textBoxConsole, processLabel, $"Started MiceTools {processLabel}: {executableArgument}");
                Thread.Sleep(500);
                return new MiceToolsSidecarProcess(process, executablePath);
            }
            catch (Exception ex)
            {
                AppendMiceToolsSidecarOutput(textBoxConsole, processLabel, $"Failed to start MiceTools {processLabel}: {ex.Message}");
                return null;
            }
        }

        private string GetMiceToolsServerBoxExecutableName(string gameDir)
        {
            if (string.IsNullOrWhiteSpace(_gameLocation2))
                return string.Empty;

            var serverBoxPath = Path.IsPathRooted(_gameLocation2)
                ? _gameLocation2
                : Path.Combine(gameDir, _gameLocation2);

            if (!File.Exists(serverBoxPath))
            {
                Console.WriteLine($"Selected ServerBox executable not found: {serverBoxPath}");
                return string.Empty;
            }

            var fullGameDir = Path.GetFullPath(gameDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var serverBoxDir = Path.GetFullPath(Path.GetDirectoryName(serverBoxPath) ?? string.Empty)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            return string.Equals(fullGameDir, serverBoxDir, StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileName(serverBoxPath)
                : serverBoxPath;
        }

        private List<MiceToolsSidecarProcess> StartMiceToolsInitialDSidecarProcesses(string loaderExe, string gameDir, bool launchServerBox, System.Windows.Controls.TextBox textBoxConsole)
        {
            var processes = new List<MiceToolsSidecarProcess>();

            var picoProcess = StartMiceToolsSidecarProcess(loaderExe, gameDir, "picodaemon.exe", "-p", "picodaemon", textBoxConsole);
            if (picoProcess != null)
                processes.Add(picoProcess);

            if (launchServerBox)
            {
                var serverBoxExe = GetMiceToolsServerBoxExecutableName(gameDir);
                var serverBoxProcess = StartMiceToolsSidecarProcess(
                    loaderExe,
                    gameDir,
                    serverBoxExe,
                    string.Empty,
                    "ServerBox",
                    textBoxConsole);

                if (serverBoxProcess != null)
                    processes.Add(serverBoxProcess);
            }

            return processes;
        }

        private bool IsLinuxLoaderInitialD45Profile()
        {
            if (_gameProfile.EmulatorType != EmulatorType.LinuxLoader)
                return false;

            if (string.Equals(_gameProfile.ProfileName, "ID4", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(_gameProfile.ProfileName, "ID4Kai", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(_gameProfile.ProfileName, "ID5", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(_gameProfile.ProfileName, "ID5EXP20", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var gameElf = Path.GetFileName(_gameLocation);
            return string.Equals(gameElf, "id4.elf", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(gameElf, "id5.elf", StringComparison.OrdinalIgnoreCase);
        }

        private void WarnLinuxLoaderPicodaemonMissing(string picodaemonPath)
        {
            if (!IsLinuxLoaderInitialD45Profile())
                return;

            try
            {
                Application.Current.Dispatcher.Invoke(() =>
                    MessageBoxHelper.WarningOK(
                        "picodaemon.exe was not found in the LinuxLoader folder.\n\n" +
                        "Card reader support will be unavailable for Initial D 4/4 Kai/5.\n\n" +
                        $"Place picodaemon.exe here:\n{picodaemonPath}"));
            }
            catch
            {
                // The warning is advisory; do not block game launch if the UI is already closing.
            }
        }

        private void WriteLinuxLoaderPicodaemonMiceConfig(string gameDir, string miceDllPath)
        {
            var miceDir = Path.Combine(gameDir, "mice");
            Directory.CreateDirectory(miceDir);

            var updates = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["mice"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["log_level"] = "4",
                    ["log_to_file"] = "true",
                    ["log_file"] = "log.txt",
                    ["apply_patches"] = "false",
                    ["patches_file"] = "patches.index",
                    ["original"] = string.Empty,
                    ["patch"] = string.Empty,
                    ["extend"] = string.Empty,
                    ["extend2"] = string.Empty
                },
                ["launcher"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["game_binary"] = "picodaemon.exe",
                    ["wait_for_debugger"] = "false",
                    ["startup_delay"] = "0",
                    ["mice_dll"] = miceDllPath,
                    ["inject"] = string.Empty
                },
                ["hooks"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["logging"] = "true",
                    ["gui"] = "true",
                    ["setupapi"] = "true",
                    ["commio"] = "true",
                    ["io"] = "true",
                    ["processes"] = "true",
                    ["network"] = "true",
                    ["time"] = "true",
                    ["registry"] = "true",
                    ["drives"] = "true",
                    ["system"] = "true",
                    ["dinput"] = "false"
                },
                ["devices"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["do_auto"] = "false",
                    ["com1"] = string.Empty,
                    ["com2"] = "pico_dev",
                    ["com3"] = string.Empty,
                    ["com5"] = string.Empty,
                    ["com6"] = string.Empty,
                    ["com7"] = string.Empty,
                    ["com8"] = string.Empty,
                    ["add_idlers"] = "false"
                }
            };

            WriteMiceToolsIniFile(Path.Combine(miceDir, "config.ini"), BuildMiceToolsIniContent(updates), updates);

            var testButton = GetMiceJoystickButton("Test", InputMapping.Test);
            var serviceButton = GetMiceJoystickButton("Service", InputMapping.Service1);
            var coinButton = GetMiceJoystickButton("Coin", InputMapping.Coin1);
            var cardInsertButton = GetMiceJoystickButton("Card Insert", InputMapping.Card1);
            var startButton = GetMiceJoystickButton("Start", InputMapping.P1ButtonStart);
            var viewChangeButton = GetMiceJoystickButton("View Change", InputMapping.P1Button1);
            var buttonsDeviceName = GetMiceDirectInputDeviceName(cardInsertButton);
            if (string.IsNullOrWhiteSpace(buttonsDeviceName))
                buttonsDeviceName = GetMiceDirectInputDeviceName(startButton, serviceButton, testButton, coinButton, viewChangeButton);

            var xinputControllerIndex = GetMiceXInputControllerIndex(cardInsertButton, testButton, serviceButton, coinButton, startButton, viewChangeButton);
            var idasUpdates = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                {
                    "CardReader", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "cardfile", GetMiceTextValue("CardFile", "InidCrd.bin") },
                        { "insert_key", "73" },
                        { "auto_insert", MiceBool(GetMiceBoolValue("Auto Card Insert", false)) }
                    }
                },
                {
                    "io3", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "test", "112" },
                        { "service", "113" },
                        { "coin", "114" },
                        { "mode", GetMiceInputMode() },
                        { "restrict_", "128" }
                    }
                },
                {
                    "xinput", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "controllerIndex", xinputControllerIndex.ToString() },
                        { "test", GetMiceXInputButtonValue("Test", InputMapping.Test, string.Empty) },
                        { "service", GetMiceXInputButtonValue("Service", InputMapping.Service1, string.Empty) },
                        { "coin", GetMiceXInputButtonValue("Coin", InputMapping.Coin1, string.Empty) },
                        { "cardInsert", GetMiceXInputButtonValue("Card Insert", InputMapping.Card1, string.Empty) }
                    }
                },
                {
                    "dinput", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "deviceName", buttonsDeviceName },
                        { "buttonsName", buttonsDeviceName },
                        { "test", GetMiceDirectInputButtonValue("Test", InputMapping.Test, 0).ToString() },
                        { "service", GetMiceDirectInputButtonValue("Service", InputMapping.Service1, 0).ToString() },
                        { "coin", GetMiceDirectInputButtonValue("Coin", InputMapping.Coin1, 0).ToString() },
                        { "cardInsert", GetMiceDirectInputButtonValue("Card Insert", InputMapping.Card1, 0).ToString() }
                    }
                }
            };

            WriteMiceToolsIniFile(Path.Combine(miceDir, "idas.ini"), BuildMiceToolsIniContent(idasUpdates), idasUpdates);
        }

        private bool PrepareLinuxLoaderPicodaemonExecutable(string linuxLoaderPicodaemonPath, string gameDir, System.Windows.Controls.TextBox textBoxConsole)
        {
            var gamePicodaemonPath = Path.Combine(gameDir, "picodaemon.exe");
            if (File.Exists(gamePicodaemonPath))
                return true;

            if (!File.Exists(linuxLoaderPicodaemonPath))
            {
                AppendMiceToolsSidecarOutput(textBoxConsole, "picodaemon", $"LinuxLoader picodaemon not found: {linuxLoaderPicodaemonPath}");
                WarnLinuxLoaderPicodaemonMissing(linuxLoaderPicodaemonPath);
                return false;
            }

            try
            {
                File.Copy(linuxLoaderPicodaemonPath, gamePicodaemonPath, false);
                AppendMiceToolsSidecarOutput(textBoxConsole, "picodaemon", $"Copied picodaemon to game folder: {gamePicodaemonPath}");
                return true;
            }
            catch (Exception ex)
            {
                AppendMiceToolsSidecarOutput(textBoxConsole, "picodaemon", $"Failed to copy picodaemon to game folder: {ex.Message}");
                return false;
            }
        }

        private MiceToolsSidecarProcess StartLinuxLoaderPicodaemonProcess(string loaderExe, string gameDir, System.Windows.Controls.TextBox textBoxConsole)
        {
            if (!IsLinuxLoaderInitialD45Profile())
                return null;

            var linuxLoaderPath = Path.GetFullPath(loaderExe);
            var linuxLoaderDir = Path.GetDirectoryName(linuxLoaderPath);
            if (string.IsNullOrWhiteSpace(linuxLoaderDir))
                return null;

            var miceExe = Path.Combine(linuxLoaderDir, "mice.exe");
            var miceDll = Path.Combine(linuxLoaderDir, "mice.dll");
            var picodaemonExe = Path.Combine(linuxLoaderDir, "picodaemon.exe");

            if (!File.Exists(miceExe))
            {
                AppendMiceToolsSidecarOutput(textBoxConsole, "picodaemon", $"LinuxLoader MiceTools loader not found: {miceExe}");
                return null;
            }

            if (!File.Exists(miceDll))
            {
                AppendMiceToolsSidecarOutput(textBoxConsole, "picodaemon", $"LinuxLoader MiceTools DLL not found: {miceDll}");
                return null;
            }

            if (!PrepareLinuxLoaderPicodaemonExecutable(picodaemonExe, gameDir, textBoxConsole))
                return null;

            try
            {
                WriteLinuxLoaderPicodaemonMiceConfig(gameDir, miceDll);
            }
            catch (Exception ex)
            {
                AppendMiceToolsSidecarOutput(textBoxConsole, "picodaemon", $"Failed to write LinuxLoader MiceTools config: {ex.Message}");
                return null;
            }

            return StartMiceToolsSidecarProcess(miceExe, gameDir, "picodaemon.exe", "-p", "picodaemon", textBoxConsole);
        }

        private MiceToolsSidecarProcess StartLinuxLoaderServerBoxProcess(string loaderExe, System.Windows.Controls.TextBox textBoxConsole)
        {
            if (string.IsNullOrWhiteSpace(_gameLocation2))
                return null;

            var serverBoxPath = Path.GetFullPath(_gameLocation2);
            if (!File.Exists(serverBoxPath))
            {
                AppendMiceToolsSidecarOutput(textBoxConsole, "ServerBox", $"LinuxLoader ServerBox not found: {serverBoxPath}");
                return null;
            }

            var serverBoxDir = Path.GetDirectoryName(serverBoxPath);
            if (string.IsNullOrWhiteSpace(serverBoxDir))
                return null;

            WriteLinuxLoaderConfigFile(serverBoxDir);

            var startInfo = new ProcessStartInfo(Path.GetFullPath(loaderExe), $"-b \"{Path.GetFileName(serverBoxPath)}\"")
            {
                UseShellExecute = false,
                WorkingDirectory = serverBoxDir,
                CreateNoWindow = false,
                WindowStyle = ProcessWindowStyle.Normal
            };

            try
            {
                var process = new Process
                {
                    StartInfo = startInfo,
                    EnableRaisingEvents = true
                };

                process.Start();
                AppendMiceToolsSidecarOutput(textBoxConsole, "ServerBox", $"Started LinuxLoader ServerBox: {serverBoxPath}");
                Thread.Sleep(1000);
                return new MiceToolsSidecarProcess(process, Path.GetFullPath(loaderExe));
            }
            catch (Exception ex)
            {
                AppendMiceToolsSidecarOutput(textBoxConsole, "ServerBox", $"Failed to start LinuxLoader ServerBox: {ex.Message}");
                return null;
            }
        }

        private static string PrepareMiceToolsBinaries(string loaderExe, string gameDir)
        {
            var sourceExe = Path.GetFullPath(loaderExe);
            var sourceDir = Path.GetDirectoryName(sourceExe);
            var targetExe = Path.Combine(gameDir, "mice.exe");

            if (string.IsNullOrWhiteSpace(sourceDir))
                return File.Exists(targetExe) ? targetExe : sourceExe;

            CopyMiceToolsBinary(Path.Combine(sourceDir, "mice.exe"), targetExe);
            CopyMiceToolsBinary(Path.Combine(sourceDir, "mice.dll"), Path.Combine(gameDir, "mice.dll"));

            return File.Exists(targetExe) ? targetExe : sourceExe;
        }

        private static void CopyMiceToolsBinary(string sourcePath, string targetPath)
        {
            if (!File.Exists(sourcePath))
                return;

            if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
                return;

            if (File.Exists(targetPath) && File.GetLastWriteTimeUtc(sourcePath) <= File.GetLastWriteTimeUtc(targetPath))
                return;

            File.Copy(sourcePath, targetPath, true);
        }

        private static void StopMiceToolsSidecarProcesses(IEnumerable<MiceToolsSidecarProcess> processes)
        {
            foreach (var sidecar in processes)
            {
                if (sidecar == null)
                    continue;

                try
                {
                    TryKillProcess(sidecar.Process);
                    TryKillMiceToolsTargetProcess(sidecar.ExecutablePath);
                }
                catch
                {
                    // Sidecar cleanup is best-effort; the main game has already exited.
                }
                finally
                {
                    sidecar.Process?.Dispose();
                }
            }
        }

        private static void TryKillMiceToolsTargetProcess(string executablePath)
        {
            if (string.IsNullOrWhiteSpace(executablePath))
                return;

            var processName = Path.GetFileNameWithoutExtension(executablePath);
            if (string.IsNullOrWhiteSpace(processName))
                return;

            var fullExecutablePath = Path.GetFullPath(executablePath);
            foreach (var process in Process.GetProcessesByName(processName))
            {
                try
                {
                    try
                    {
                        var runningPath = process.MainModule?.FileName;
                        if (!string.IsNullOrWhiteSpace(runningPath) &&
                            !string.Equals(Path.GetFullPath(runningPath), fullExecutablePath, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                    }
                    catch
                    {
                        // Fall back to image-name cleanup, matching the launch.bat taskkill behavior.
                    }

                    TryKillProcess(process);
                }
                finally
                {
                    process.Dispose();
                }
            }
        }

        private bool ShouldRunGenericSecondExecutable()
        {
            return _twoExes &&
                   _gameProfile.EmulatorType != EmulatorType.MiceTools &&
                   _gameProfile.EmulatorType != EmulatorType.LinuxLoader;
        }

        private static void WriteMiceToolsIniFile(string filePath, string fallbackContent, Dictionary<string, Dictionary<string, string>> updates)
        {
            var content = File.Exists(filePath) ? File.ReadAllText(filePath) : fallbackContent;
            File.WriteAllText(filePath, UpdateMiceToolsIniContent(content, updates));
        }

        private static string BuildMiceToolsIniContent(Dictionary<string, Dictionary<string, string>> sections)
        {
            var content = new StringBuilder();
            foreach (var section in sections)
            {
                if (content.Length > 0)
                    content.AppendLine();

                content.AppendLine($"[{section.Key}]");
                foreach (var value in section.Value)
                    content.AppendLine($"{value.Key} = {value.Value}");
            }

            return content.ToString();
        }

        private static void RemoveMiceToolsIniValue(string filePath, string sectionName, string keyName)
        {
            if (!File.Exists(filePath))
                return;

            var content = File.ReadAllText(filePath);
            var newLine = content.Contains("\r\n") ? "\r\n" : "\n";
            var lines = content.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n').ToList();
            var endsWithNewLine = lines.Count > 0 && lines[lines.Count - 1] == string.Empty;
            if (endsWithNewLine)
                lines.RemoveAt(lines.Count - 1);

            var inSection = false;
            for (var i = 0; i < lines.Count; i++)
            {
                var sectionMatch = Regex.Match(lines[i], @"^\s*\[(?<section>[^\]]+)\]\s*$");
                if (sectionMatch.Success)
                {
                    inSection = string.Equals(sectionMatch.Groups["section"].Value, sectionName, StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (!inSection)
                    continue;

                var keyMatch = Regex.Match(lines[i], @"^\s*(?<key>[^#;\[\]=][^=]*?)\s*=");
                if (!keyMatch.Success)
                    continue;

                if (!string.Equals(keyMatch.Groups["key"].Value.Trim(), keyName, StringComparison.OrdinalIgnoreCase))
                    continue;

                lines.RemoveAt(i);
                i--;
            }

            File.WriteAllText(filePath, string.Join(newLine, lines) + newLine);
        }

        private static string UpdateMiceToolsIniContent(string content, Dictionary<string, Dictionary<string, string>> updates)
        {
            var newLine = content.Contains("\r\n") ? "\r\n" : "\n";
            var lines = content.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n').ToList();
            var endsWithNewLine = lines.Count > 0 && lines[lines.Count - 1] == string.Empty;
            if (endsWithNewLine)
                lines.RemoveAt(lines.Count - 1);

            foreach (var section in updates)
            {
                UpsertMiceToolsIniSection(lines, section.Key, section.Value);
            }

            var result = string.Join(newLine, lines);
            return result + newLine;
        }

        private static void UpsertMiceToolsIniSection(List<string> lines, string sectionName, Dictionary<string, string> values)
        {
            var sectionStart = -1;
            var sectionEnd = lines.Count;

            for (var i = 0; i < lines.Count; i++)
            {
                var match = Regex.Match(lines[i], @"^\s*\[(?<section>[^\]]+)\]\s*$");
                if (!match.Success)
                    continue;

                if (sectionStart >= 0)
                {
                    sectionEnd = i;
                    break;
                }

                if (string.Equals(match.Groups["section"].Value, sectionName, StringComparison.OrdinalIgnoreCase))
                {
                    sectionStart = i;
                }
            }

            if (sectionStart < 0)
            {
                if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[lines.Count - 1]))
                    lines.Add(string.Empty);

                lines.Add($"[{sectionName}]");
                foreach (var value in values)
                    lines.Add($"{value.Key} = {value.Value}");
                return;
            }

            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = sectionStart + 1; i < sectionEnd; i++)
            {
                var match = Regex.Match(lines[i], @"^(?<prefix>\s*)(?<key>[^#;\[\]=][^=]*?)(?<separator>\s*=\s*)(?<value>.*)$");
                if (!match.Success)
                    continue;

                var key = match.Groups["key"].Value.Trim();
                if (!values.TryGetValue(key, out var newValue))
                    continue;

                lines[i] = $"{match.Groups["prefix"].Value}{key}{match.Groups["separator"].Value}{newValue}";
                written.Add(key);
            }

            var insertAt = sectionEnd;
            foreach (var value in values)
            {
                if (written.Contains(value.Key))
                    continue;

                lines.Insert(insertAt, $"{value.Key} = {value.Value}");
                insertAt++;
            }
        }

        private static void DeleteLegacyMiceToolsConfigFile(string filePath)
        {
            if (!File.Exists(filePath))
                return;

            try
            {
                var content = File.ReadAllText(filePath);
                if (content.Contains("[mice]") || content.Contains("[CardReader]") || content.Contains("[io3]"))
                    File.Delete(filePath);
            }
            catch
            {
                // Stale root configs are non-fatal; MiceTools reads the files under the mice folder.
            }
        }

        private void WriteMiceToolsConfigFiles(string gameDir, string gameExeName, bool windowed)
        {
            var miceDir = Path.Combine(gameDir, "mice");
            Directory.CreateDirectory(miceDir);

            var width = GetMiceIntValue("ResolutionWidth", 1360);
            var height = GetMiceIntValue("ResolutionHeight", 768);
            var logLevel = GetMiceIntValue("LogLevel", 4);
            var logToFile = GetMiceBoolValue("LogToFile", true);
            var freePlay = GetMiceBoolValue("FreePlay", true);
            var inputMode = GetMiceInputMode();
            var regionValue = GetMiceRegionValue();
            var useChineseNetworkDefaults = _gameProfile.EmulationProfile == EmulationProfile.MiceInitialD && regionValue == 8;

            var pcbSerial = GetMiceTextValue(new[] { "pcb_serial", "PcbSerial" }, GetDefaultMiceInitialDPcbSerial(gameExeName));
            var keychipSerial = GetMiceTextValue(new[] { "keychip_serial", "KeychipSerial" }, GetDefaultMiceInitialDKeychipSerial(gameExeName));
            var naominetJp = GetMiceTextValue(new[] { "naominet_jp", "NaominetJP" }, useChineseNetworkDefaults ? "192.168.1.11" : "134.65.56.170");
            var ibNaominetJp = GetMiceTextValue("ib_naominet_jp", useChineseNetworkDefaults ? naominetJp : "127.0.0.1");
            var aimeNaominetJp = GetMiceTextValue("aime_naominet_jp", useChineseNetworkDefaults ? naominetJp : "134.65.56.170");

            var testButton = GetMiceJoystickButton("Test", InputMapping.Test);
            var serviceButton = GetMiceJoystickButton("Service", InputMapping.Service1);
            var coinButton = GetMiceJoystickButton("Coin", InputMapping.Coin1);
            var cardInsertButton = GetMiceJoystickButton("Card Insert", InputMapping.Card1);
            var startButton = GetMiceJoystickButton("Start", InputMapping.P1ButtonStart);
            var viewChangeButton = GetMiceJoystickButton("View Change", InputMapping.P1Button1);
            var menuUpButton = GetMiceJoystickButton("Menu Up", InputMapping.P1ButtonUp);
            var menuDownButton = GetMiceJoystickButton("Menu Down", InputMapping.P1ButtonDown);
            var menuLeftButton = GetMiceJoystickButton("Menu Left", InputMapping.P1ButtonLeft);
            var menuRightButton = GetMiceJoystickButton("Menu Right", InputMapping.P1ButtonRight);
            var shiftDownButton = GetMiceJoystickButton("Shift Down", InputMapping.P2ButtonDown);
            var shiftUpButton = GetMiceJoystickButton("Shift Up", InputMapping.P2ButtonUp);
            var wheelAxis = GetMiceJoystickAxis("Wheel Axis", AnalogType.Wheel, InputMapping.Analog0);
            var gasAxis = GetMiceJoystickAxis("Gas", AnalogType.Gas, InputMapping.Analog2);
            var brakeAxis = GetMiceJoystickAxis("Brake", AnalogType.Brake, InputMapping.Analog4);
            var wheelDeviceName = GetMiceDirectInputDeviceName(wheelAxis);
            if (string.IsNullOrWhiteSpace(wheelDeviceName))
                wheelDeviceName = GetMiceDirectInputDeviceName(startButton, viewChangeButton, menuUpButton, menuDownButton, menuLeftButton, menuRightButton, testButton, serviceButton, coinButton, cardInsertButton, shiftDownButton, shiftUpButton);

            var buttonsDeviceName = GetMiceDirectInputDeviceName(startButton, serviceButton, testButton, coinButton, cardInsertButton, viewChangeButton, menuUpButton, menuDownButton, menuLeftButton, menuRightButton);
            if (string.Equals(buttonsDeviceName, wheelDeviceName, StringComparison.OrdinalIgnoreCase))
                buttonsDeviceName = string.Empty;

            var pedalsDeviceName = GetMiceDirectInputDeviceName(gasAxis, brakeAxis);
            if (string.Equals(pedalsDeviceName, wheelDeviceName, StringComparison.OrdinalIgnoreCase))
                pedalsDeviceName = string.Empty;

            var shifterDeviceName = GetMiceDirectInputDeviceName(shiftDownButton, shiftUpButton);
            if (string.Equals(shifterDeviceName, wheelDeviceName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(shifterDeviceName, pedalsDeviceName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(shifterDeviceName, buttonsDeviceName, StringComparison.OrdinalIgnoreCase))
            {
                shifterDeviceName = string.Empty;
            }

            var xinputControllerIndex = GetMiceXInputControllerIndex(wheelAxis, gasAxis, brakeAxis, startButton, viewChangeButton,
                menuUpButton, menuDownButton, menuLeftButton, menuRightButton, testButton, serviceButton, coinButton, cardInsertButton, shiftDownButton, shiftUpButton);
            var xinputWheelAxis = GetMiceXInputAxisValue("Wheel Axis", AnalogType.Wheel, InputMapping.Analog0, string.Empty);
            var xinputAccelAxis = GetMiceXInputAxisValue("Gas", AnalogType.Gas, InputMapping.Analog2, string.Empty);
            var xinputBrakeAxis = GetMiceXInputAxisValue("Brake", AnalogType.Brake, InputMapping.Analog4, string.Empty);

            var configUpdates = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                {
                    "mice", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "log_level", logLevel.ToString() },
                        { "log_to_file", MiceBool(logToFile) },
                        { "log_file", "log.txt" },
                        { "apply_patches", "false" },
                        { "patches_file", "patches.index" },
                        { "original", string.Empty },
                        { "patch", string.Empty },
                        { "extend", string.Empty },
                        { "extend2", string.Empty }
                    }
                },
                {
                    "launcher", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "game_binary", gameExeName },
                        { "wait_for_debugger", "false" },
                        { "startup_delay", "0" },
                        { "mice_dll", "mice.dll" },
                        { "inject", string.Empty }
                    }
                },
                {
                    "sysconf", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "platform", GetMicePlatformValue().ToString() },
                        { "region", regionValue.ToString() },
                        { "rental", "false" },
                        { "dipsw", GetMiceTextValue("DipSwitch", "60") },
                        { "freeplay", MiceBool(freePlay) },
                        { "credit_rate", GetMiceIntValue("CreditRate", 1).ToString() },
                        { "pcb_serial", pcbSerial },
                        { "keychip_serial", keychipSerial },
                        { "keychip_subnet", GetMiceTextValue("KeychipSubnet", "192.168.37.0/24") }
                    }
                },
                {
                    "window", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "windowed", MiceBool(windowed) },
                        { "borderless", MiceBool(GetMiceBoolValue("Borderless", false)) },
                        { "adaptor", GetMiceIntValue("DisplayAdaptor", 0).ToString() },
                        { "centre", MiceBool(GetMiceBoolValue("CenterWindow", true)) },
                        { "x", GetMiceIntValue("WindowX", 0).ToString() },
                        { "y", GetMiceIntValue("WindowY", 0).ToString() },
                        { "nosize", MiceBool(GetMiceBoolValue("NoResize", false)) },
                        { "dipsw", "false" },
                        { "w", width.ToString() },
                        { "h", height.ToString() }
                    }
                },
                {
                    "network", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "ip_address", GetMiceTextValue("IpAddress", "192.168.37.101") },
                        { "subnet_mask", GetMiceTextValue("SubnetMask", "255.255.255.0") },
                        { "gateway", GetMiceTextValue("Gateway", "192.168.37.254") },
                        { "primary_dns", GetMiceTextValue("PrimaryDns", "192.168.37.254") },
                        { "secondary_dns", GetMiceTextValue("SecondaryDns", "0.0.0.0") },
                        { "upstream_dns_server", GetMiceTextValue("UpstreamDnsServer", "0.0.0.0") },
                        { "naominet_jp", naominetJp },
                        { "ib_naominet_jp", ibNaominetJp },
                        { "aime_naominet_jp", aimeNaominetJp },
                        { "tenporouter_loc", "10.0.0.254" },
                        { "bbrouter_loc", "10.0.0.254" },
                        { "mobirouter_loc", "10.0.0.254" },
                        { "dslrouter_loc", "10.0.0.254" },
                        { "mac", GetMiceTextValue("MacAddressSuffix", "0A2F1D") }
                    }
                },
                {
                    "drivers", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "columba", "true" },
                        { "mxsram", "true" },
                        { "mxsuperio", "true" },
                        { "mxjvs", "true" },
                        { "mxhwreset", "true" },
                        { "mxsmbus", "true" },
                        { "mxparallel", "true" },
                        { "htsysmnt", "true" },
                        { "platform", "true" }
                    }
                },
                {
                    "hooks", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "logging", "true" },
                        { "gui", "true" },
                        { "setupapi", "true" },
                        { "commio", "true" },
                        { "io", "true" },
                        { "processes", "true" },
                        { "network", "true" },
                        { "time", "true" },
                        { "registry", "true" },
                        { "drives", "true" },
                        { "system", "true" },
                        { "dinput", "true" }
                    }
                },
                {
                    "keys", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "test", "112" },
                        { "service", "113" },
                        { "card_p1", "13" },
                        { "card_p2", "32" }
                    }
                },
                {
                    "devices", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "do_auto", "true" },
                        { "com1", string.Empty },
                        { "com2", string.Empty },
                        { "com3", string.Empty },
                        { "com5", string.Empty },
                        { "com6", string.Empty },
                        { "com7", string.Empty },
                        { "com8", string.Empty },
                        { "add_idlers", "true" }
                    }
                },
                {
                    "aime", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "player1_card", string.Empty },
                        { "player1_cardfile", "aime1.txt" },
                        { "player2_card", string.Empty },
                        { "player2_cardfile", "aime2.txt" }
                    }
                },
                {
                    "ffb", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "enable", MiceBool(GetMiceBoolValue("Enable FFB", true)) },
                        { "constantForceStrength", GetMiceIntValue("FFB Constant Force", 100).ToString() },
                        { "damperStrength", GetMiceIntValue("FFB Damper", 100).ToString() },
                        { "rumbleStrength", GetMiceIntValue("FFB Rumble", 100).ToString() },
                        { "rumbleDuration", GetMiceIntValue("FFB Rumble Duration", 100).ToString() },
                        { "baseDamperStrength", GetMiceIntValue("FFB Base Damper", 20).ToString() },
                        { "deadBand", GetMiceIntValue("FFB Dead Band", 20).ToString() }
                    }
                }
            };

            var idasUpdates = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                {
                    "CardReader", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "cardfile", GetMiceTextValue("CardFile", "InidCrd.bin") },
                        { "insert_key", "73" },
                        { "auto_insert", MiceBool(GetMiceBoolValue("Auto Card Insert", false)) }
                    }
                },
                {
                    "ShaderPatch", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "enable", MiceBool(GetMiceBoolValue("ShaderPatch", false)) }
                    }
                },
                {
                    "Coins", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "start", GetMiceIntValue("CoinStart", 1).ToString() },
                        { "continues", GetMiceIntValue("CoinContinue", 1).ToString() },
                        { "card", GetMiceIntValue("CoinCard", 3).ToString() },
                        { "car", GetMiceIntValue("CoinCar", 3).ToString() }
                    }
                },
                {
                    "ServerBox", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "offlineMode", MiceBool(GetMiceBoolValue("OfflineMode", true)) },
                        { "skipInitialization", MiceBool(GetMiceBoolValue("SkipInitialization", true)) },
                        { "inshop_subnet", GetMiceTextValue("InShopSubnet", "192.168.1.0/24") },
                        { "inshop_ip", GetMiceTextValue("InShopIP", "0.0.0.0") },
                        { "simulateNetwork", MiceBool(GetMiceBoolValue("SimulateNetwork", false)) }
                    }
                },
                {
                    "io3", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "test", "112" },
                        { "service", "113" },
                        { "coin", "114" },
                        { "mode", inputMode },
                        { "restrict_", "128" }
                    }
                },
                {
                    "xinput", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "controllerIndex", xinputControllerIndex.ToString() },
                        { "singleStickSteering", MiceBool(GetMiceBoolValue("singleStickSteering", true)) },
                        { "linearSteering", MiceBool(GetMiceBoolValue("linearSteering", true)) },
                        { "leftStickDeadzone", GetMiceIntValue("leftStickDeadzone", 7849).ToString() },
                        { "rightStickDeadzone", GetMiceIntValue("rightStickDeadzone", 8689).ToString() },
                        { "test", GetMiceXInputButtonValue("Test", InputMapping.Test, string.Empty) },
                        { "service", GetMiceXInputButtonValue("Service", InputMapping.Service1, string.Empty) },
                        { "coin", GetMiceXInputButtonValue("Coin", InputMapping.Coin1, string.Empty) },
                        { "cardInsert", GetMiceXInputButtonValue("Card Insert", InputMapping.Card1, string.Empty) },
                        { "up", GetMiceXInputButtonValue("Menu Up", InputMapping.P1ButtonUp, "DPadUp") },
                        { "down", GetMiceXInputButtonValue("Menu Down", InputMapping.P1ButtonDown, "DPadDown") },
                        { "left", GetMiceXInputButtonValue("Menu Left", InputMapping.P1ButtonLeft, "DPadLeft") },
                        { "right", GetMiceXInputButtonValue("Menu Right", InputMapping.P1ButtonRight, "DPadRight") },
                        { "start", GetMiceXInputButtonValue("Start", InputMapping.P1ButtonStart, "Start|A") },
                        { "viewChg", GetMiceXInputButtonValue("View Change", InputMapping.P1Button1, "Back|B") },
                        { "shiftDn", GetMiceXInputButtonValue("Shift Down", InputMapping.P2ButtonDown, "Y|LeftShoulder") },
                        { "shiftUp", GetMiceXInputButtonValue("Shift Up", InputMapping.P2ButtonUp, "X|RightShoulder") },
                        { "wheelAxis", xinputWheelAxis },
                        { "accelAxis", xinputAccelAxis },
                        { "brakeAxis", xinputBrakeAxis }
                    }
                },
                {
                    "dinput", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "deviceName", wheelDeviceName },
                        { "buttonsName", buttonsDeviceName },
                        { "pedalsName", pedalsDeviceName },
                        { "shifterName", shifterDeviceName },
                        { "brakeAxis", GetMiceDirectInputAxisValue("Brake", AnalogType.Brake, InputMapping.Analog4, "RZ") },
                        { "accelAxis", GetMiceDirectInputAxisValue("Gas", AnalogType.Gas, InputMapping.Analog2, "Y") },
                        { "test", GetMiceDirectInputButtonValue("Test", InputMapping.Test, 0).ToString() },
                        { "service", GetMiceDirectInputButtonValue("Service", InputMapping.Service1, 0).ToString() },
                        { "coin", GetMiceDirectInputButtonValue("Coin", InputMapping.Coin1, 0).ToString() },
                        { "cardInsert", GetMiceDirectInputButtonValue("Card Insert", InputMapping.Card1, 0).ToString() },
                        { "up", GetMiceDirectInputButtonValue("Menu Up", InputMapping.P1ButtonUp, 0).ToString() },
                        { "down", GetMiceDirectInputButtonValue("Menu Down", InputMapping.P1ButtonDown, 0).ToString() },
                        { "left", GetMiceDirectInputButtonValue("Menu Left", InputMapping.P1ButtonLeft, 0).ToString() },
                        { "right", GetMiceDirectInputButtonValue("Menu Right", InputMapping.P1ButtonRight, 0).ToString() },
                        { "start", GetMiceDirectInputButtonValue("Start", InputMapping.P1ButtonStart, 0).ToString() },
                        { "viewChg", GetMiceDirectInputButtonValue("View Change", InputMapping.P1Button1, 0).ToString() },
                        { "shiftDn", GetMiceDirectInputButtonValue("Shift Down", InputMapping.P2ButtonDown, 0).ToString() },
                        { "shiftUp", GetMiceDirectInputButtonValue("Shift Up", InputMapping.P2ButtonUp, 0).ToString() },
                        { "reverseAccelAxis", MiceBool(GetMiceDirectInputAxisReverse("Gas", AnalogType.Gas, InputMapping.Analog2, false)) },
                        { "reverseBrakeAxis", MiceBool(GetMiceDirectInputAxisReverse("Brake", AnalogType.Brake, InputMapping.Analog4, false)) }
                    }
                }
            };

            var config = new StringBuilder();
            config.AppendLine("[mice]");
            config.AppendLine($"log_level = {logLevel}");
            config.AppendLine($"log_to_file = {MiceBool(logToFile)}");
            config.AppendLine("log_file = log.txt");
            config.AppendLine("apply_patches = false");
            config.AppendLine("patches_file = patches.index");
            config.AppendLine("original =");
            config.AppendLine("patch =");
            config.AppendLine("extend =");
            config.AppendLine("extend2 =");
            config.AppendLine();
            config.AppendLine("[launcher]");
            config.AppendLine($"game_binary = {gameExeName}");
            config.AppendLine("wait_for_debugger = false");
            config.AppendLine("startup_delay = 0");
            config.AppendLine("mice_dll = mice.dll");
            config.AppendLine("inject =");
            config.AppendLine();
            config.AppendLine("[sysconf]");
            config.AppendLine($"platform = {GetMicePlatformValue()}");
            config.AppendLine($"region = {regionValue}");
            config.AppendLine("rental = false");
            config.AppendLine($"dipsw = {GetMiceTextValue("DipSwitch", "60")}");
            config.AppendLine($"freeplay = {MiceBool(freePlay)}");
            config.AppendLine($"credit_rate = {GetMiceIntValue("CreditRate", 1)}");
            config.AppendLine($"pcb_serial = {pcbSerial}");
            config.AppendLine($"keychip_serial = {keychipSerial}");
            config.AppendLine($"keychip_subnet = {GetMiceTextValue("KeychipSubnet", "192.168.37.0/24")}");
            config.AppendLine();
            config.AppendLine("[window]");
            config.AppendLine($"windowed = {MiceBool(windowed)}");
            config.AppendLine($"borderless = {MiceBool(GetMiceBoolValue("Borderless", false))}");
            config.AppendLine($"adaptor = {GetMiceIntValue("DisplayAdaptor", 0)}");
            config.AppendLine($"centre = {MiceBool(GetMiceBoolValue("CenterWindow", true))}");
            config.AppendLine($"x = {GetMiceIntValue("WindowX", 0)}");
            config.AppendLine($"y = {GetMiceIntValue("WindowY", 0)}");
            config.AppendLine($"nosize = {MiceBool(GetMiceBoolValue("NoResize", false))}");
            config.AppendLine("dipsw = false");
            config.AppendLine($"w = {width}");
            config.AppendLine($"h = {height}");
            config.AppendLine();
            config.AppendLine("[network]");
            config.AppendLine($"ip_address = {GetMiceTextValue("IpAddress", "192.168.37.101")}");
            config.AppendLine($"subnet_mask = {GetMiceTextValue("SubnetMask", "255.255.255.0")}");
            config.AppendLine($"gateway = {GetMiceTextValue("Gateway", "192.168.37.254")}");
            config.AppendLine($"primary_dns = {GetMiceTextValue("PrimaryDns", "192.168.37.254")}");
            config.AppendLine($"secondary_dns = {GetMiceTextValue("SecondaryDns", "0.0.0.0")}");
            config.AppendLine($"upstream_dns_server = {GetMiceTextValue("UpstreamDnsServer", "0.0.0.0")}");
            config.AppendLine($"naominet_jp = {naominetJp}");
            config.AppendLine($"ib_naominet_jp = {ibNaominetJp}");
            config.AppendLine($"aime_naominet_jp = {aimeNaominetJp}");
            config.AppendLine("tenporouter_loc = 10.0.0.254");
            config.AppendLine("bbrouter_loc = 10.0.0.254");
            config.AppendLine("mobirouter_loc = 10.0.0.254");
            config.AppendLine("dslrouter_loc = 10.0.0.254");
            config.AppendLine($"mac = {GetMiceTextValue("MacAddressSuffix", "0A2F1D")}");
            config.AppendLine();
            config.AppendLine("[drivers]");
            config.AppendLine("columba = true");
            config.AppendLine("mxsram = true");
            config.AppendLine("mxsuperio = true");
            config.AppendLine("mxjvs = true");
            config.AppendLine("mxhwreset = true");
            config.AppendLine("mxsmbus = true");
            config.AppendLine("mxparallel = true");
            config.AppendLine("htsysmnt = true");
            config.AppendLine("platform = true");
            config.AppendLine();
            config.AppendLine("[hooks]");
            config.AppendLine("logging = true");
            config.AppendLine("gui = true");
            config.AppendLine("setupapi = true");
            config.AppendLine("commio = true");
            config.AppendLine("io = true");
            config.AppendLine("processes = true");
            config.AppendLine("network = true");
            config.AppendLine("time = true");
            config.AppendLine("registry = true");
            config.AppendLine("drives = true");
            config.AppendLine("system = true");
            config.AppendLine("dinput = true");
            config.AppendLine();
            config.AppendLine("[keys]");
            config.AppendLine("test = 112");
            config.AppendLine("service = 113");
            config.AppendLine("card_p1 = 13");
            config.AppendLine("card_p2 = 32");
            config.AppendLine();
            config.AppendLine("[devices]");
            config.AppendLine("do_auto = true");
            config.AppendLine("com1 =");
            config.AppendLine("com2 =");
            config.AppendLine("com3 =");
            config.AppendLine("com5 =");
            config.AppendLine("com6 =");
            config.AppendLine("com7 =");
            config.AppendLine("com8 =");
            config.AppendLine("add_idlers = true");
            config.AppendLine();
            config.AppendLine("[aime]");
            config.AppendLine("player1_card =");
            config.AppendLine("player1_cardfile = aime1.txt");
            config.AppendLine("player2_card =");
            config.AppendLine("player2_cardfile = aime2.txt");
            config.AppendLine();
            config.AppendLine("[ffb]");
            config.AppendLine($"enable = {MiceBool(GetMiceBoolValue("Enable FFB", true))}");
            config.AppendLine($"constantForceStrength = {GetMiceIntValue("FFB Constant Force", 100)}");
            config.AppendLine($"damperStrength = {GetMiceIntValue("FFB Damper", 100)}");
            config.AppendLine($"rumbleStrength = {GetMiceIntValue("FFB Rumble", 100)}");
            config.AppendLine($"rumbleDuration = {GetMiceIntValue("FFB Rumble Duration", 100)}");
            config.AppendLine($"baseDamperStrength = {GetMiceIntValue("FFB Base Damper", 20)}");
            config.AppendLine($"deadBand = {GetMiceIntValue("FFB Dead Band", 20)}");

            var idas = new StringBuilder();
            idas.AppendLine("[CardReader]");
            idas.AppendLine($"cardfile = {GetMiceTextValue("CardFile", "InidCrd.bin")}");
            idas.AppendLine("insert_key = 73");
            idas.AppendLine($"auto_insert = {MiceBool(GetMiceBoolValue("Auto Card Insert", false))}");
            idas.AppendLine();
            idas.AppendLine("[ShaderPatch]");
            idas.AppendLine($"enable = {MiceBool(GetMiceBoolValue("ShaderPatch", false))}");
            idas.AppendLine();
            idas.AppendLine("[Coins]");
            idas.AppendLine($"start = {GetMiceIntValue("CoinStart", 1)}");
            idas.AppendLine($"continues = {GetMiceIntValue("CoinContinue", 1)}");
            idas.AppendLine($"card = {GetMiceIntValue("CoinCard", 3)}");
            idas.AppendLine($"car = {GetMiceIntValue("CoinCar", 3)}");
            idas.AppendLine();
            idas.AppendLine("[ServerBox]");
            idas.AppendLine($"offlineMode = {MiceBool(GetMiceBoolValue("OfflineMode", true))}");
            idas.AppendLine($"skipInitialization = {MiceBool(GetMiceBoolValue("SkipInitialization", true))}");
            idas.AppendLine($"inshop_subnet = {GetMiceTextValue("InShopSubnet", "192.168.1.0/24")}");
            idas.AppendLine($"inshop_ip = {GetMiceTextValue("InShopIP", "0.0.0.0")}");
            idas.AppendLine($"simulateNetwork = {MiceBool(GetMiceBoolValue("SimulateNetwork", false))}");
            idas.AppendLine();
            idas.AppendLine("[io3]");
            idas.AppendLine("test = 112");
            idas.AppendLine("service = 113");
            idas.AppendLine("coin = 114");
            idas.AppendLine($"mode = {inputMode}");
            idas.AppendLine("restrict_ = 128");
            idas.AppendLine();
            idas.AppendLine("[xinput]");
            idas.AppendLine($"controllerIndex = {xinputControllerIndex}");
            idas.AppendLine($"singleStickSteering = {MiceBool(GetMiceBoolValue("singleStickSteering", true))}");
            idas.AppendLine($"linearSteering = {MiceBool(GetMiceBoolValue("linearSteering", true))}");
            idas.AppendLine($"leftStickDeadzone = {GetMiceIntValue("leftStickDeadzone", 7849)}");
            idas.AppendLine($"rightStickDeadzone = {GetMiceIntValue("rightStickDeadzone", 8689)}");
            idas.AppendLine($"test = {GetMiceXInputButtonValue("Test", InputMapping.Test, string.Empty)}");
            idas.AppendLine($"service = {GetMiceXInputButtonValue("Service", InputMapping.Service1, string.Empty)}");
            idas.AppendLine($"coin = {GetMiceXInputButtonValue("Coin", InputMapping.Coin1, string.Empty)}");
            idas.AppendLine($"cardInsert = {GetMiceXInputButtonValue("Card Insert", InputMapping.Card1, string.Empty)}");
            idas.AppendLine($"up = {GetMiceXInputButtonValue("Menu Up", InputMapping.P1ButtonUp, "DPadUp")}");
            idas.AppendLine($"down = {GetMiceXInputButtonValue("Menu Down", InputMapping.P1ButtonDown, "DPadDown")}");
            idas.AppendLine($"left = {GetMiceXInputButtonValue("Menu Left", InputMapping.P1ButtonLeft, "DPadLeft")}");
            idas.AppendLine($"right = {GetMiceXInputButtonValue("Menu Right", InputMapping.P1ButtonRight, "DPadRight")}");
            idas.AppendLine($"start = {GetMiceXInputButtonValue("Start", InputMapping.P1ButtonStart, "Start|A")}");
            idas.AppendLine($"viewChg = {GetMiceXInputButtonValue("View Change", InputMapping.P1Button1, "Back|B")}");
            idas.AppendLine($"shiftDn = {GetMiceXInputButtonValue("Shift Down", InputMapping.P2ButtonDown, "Y|LeftShoulder")}");
            idas.AppendLine($"shiftUp = {GetMiceXInputButtonValue("Shift Up", InputMapping.P2ButtonUp, "X|RightShoulder")}");
            idas.AppendLine($"wheelAxis = {xinputWheelAxis}");
            idas.AppendLine($"accelAxis = {xinputAccelAxis}");
            idas.AppendLine($"brakeAxis = {xinputBrakeAxis}");
            idas.AppendLine();
            idas.AppendLine("[dinput]");
            idas.AppendLine($"deviceName = {wheelDeviceName}");
            idas.AppendLine($"buttonsName = {buttonsDeviceName}");
            idas.AppendLine($"pedalsName = {pedalsDeviceName}");
            idas.AppendLine($"shifterName = {shifterDeviceName}");
            idas.AppendLine($"brakeAxis = {GetMiceDirectInputAxisValue("Brake", AnalogType.Brake, InputMapping.Analog4, "RZ")}");
            idas.AppendLine($"accelAxis = {GetMiceDirectInputAxisValue("Gas", AnalogType.Gas, InputMapping.Analog2, "Y")}");
            idas.AppendLine($"test = {GetMiceDirectInputButtonValue("Test", InputMapping.Test, 0)}");
            idas.AppendLine($"service = {GetMiceDirectInputButtonValue("Service", InputMapping.Service1, 0)}");
            idas.AppendLine($"coin = {GetMiceDirectInputButtonValue("Coin", InputMapping.Coin1, 0)}");
            idas.AppendLine($"cardInsert = {GetMiceDirectInputButtonValue("Card Insert", InputMapping.Card1, 0)}");
            idas.AppendLine($"up = {GetMiceDirectInputButtonValue("Menu Up", InputMapping.P1ButtonUp, 0)}");
            idas.AppendLine($"down = {GetMiceDirectInputButtonValue("Menu Down", InputMapping.P1ButtonDown, 0)}");
            idas.AppendLine($"left = {GetMiceDirectInputButtonValue("Menu Left", InputMapping.P1ButtonLeft, 0)}");
            idas.AppendLine($"right = {GetMiceDirectInputButtonValue("Menu Right", InputMapping.P1ButtonRight, 0)}");
            idas.AppendLine($"start = {GetMiceDirectInputButtonValue("Start", InputMapping.P1ButtonStart, 0)}");
            idas.AppendLine($"viewChg = {GetMiceDirectInputButtonValue("View Change", InputMapping.P1Button1, 0)}");
            idas.AppendLine($"shiftDn = {GetMiceDirectInputButtonValue("Shift Down", InputMapping.P2ButtonDown, 0)}");
            idas.AppendLine($"shiftUp = {GetMiceDirectInputButtonValue("Shift Up", InputMapping.P2ButtonUp, 0)}");
            idas.AppendLine($"reverseAccelAxis = {MiceBool(GetMiceDirectInputAxisReverse("Gas", AnalogType.Gas, InputMapping.Analog2, false))}");
            idas.AppendLine($"reverseBrakeAxis = {MiceBool(GetMiceDirectInputAxisReverse("Brake", AnalogType.Brake, InputMapping.Analog4, false))}");

            WriteMiceToolsIniFile(Path.Combine(miceDir, "config.ini"), config.ToString(), configUpdates);
            RemoveMiceToolsIniValue(Path.Combine(miceDir, "config.ini"), "launcher", "boot_switch_wait_ms");
            WriteMiceToolsIniFile(Path.Combine(miceDir, "idas.ini"), idas.ToString(), idasUpdates);
            DeleteLegacyMiceToolsConfigFile(Path.Combine(gameDir, "config.ini"));
            DeleteLegacyMiceToolsConfigFile(Path.Combine(gameDir, "idas.ini"));
        }

        private void WriteLinuxLoaderConfigFile(string gameDir)
        {
            var kittenDir = Path.Combine(gameDir, "kitten");
            Directory.CreateDirectory(kittenDir);

            var width = GetMiceIntValue("ResolutionWidth", 1360);
            var height = GetMiceIntValue("ResolutionHeight", 768);
            var windowed = _gameProfile.ConfigValues.Any(x => x.FieldName == "Windowed" && x.FieldValue == "1") ||
                           _gameProfile.ConfigValues.Any(x => x.FieldName == "DisplayMode" && x.FieldValue == "Windowed");
            var isInitialD4Export = IsInitialD4ExportProfile();
            var offlineMode = isInitialD4Export ? false : GetMiceBoolValue("OfflineMode", true);
            var networkRedirect = GetMiceTextValue(new[] { "naominet_jp", "NetworkRedirect" }, "127.0.0.1");
            var networkRouter = GetMiceTextValue(new[] { "Gateway", "NetworkRouter" }, "10.0.0.254");
            var networkSubnet = GetMiceTextValue(new[] { "InShopSubnet", "NetworkSubnet" }, isInitialD4Export ? "192.168.3.0/24" : "192.168.37.0/24");
            var simulateNetwork = isInitialD4Export ? true : GetMiceBoolValue("SimulateNetwork", false);
            var keychipSerial = GetLinuxLoaderKeychipSerialValue();
            var inputMode = GetLinuxLoaderInputModeValue();

            var testButton = GetMiceJoystickButton("Test", InputMapping.Test);
            var serviceButton = GetMiceJoystickButton("Service", InputMapping.Service1);
            var coinButton = GetMiceJoystickButton("Coin", InputMapping.Coin1);
            var startButton = GetMiceJoystickButton("Start", InputMapping.P1ButtonStart);
            var viewChangeButton = GetMiceJoystickButton("View Change", InputMapping.P1Button1);
            var menuUpButton = GetMiceJoystickButton("Menu Up", InputMapping.P1ButtonUp);
            var menuDownButton = GetMiceJoystickButton("Menu Down", InputMapping.P1ButtonDown);
            var menuLeftButton = GetMiceJoystickButton("Menu Left", InputMapping.P1ButtonLeft);
            var menuRightButton = GetMiceJoystickButton("Menu Right", InputMapping.P1ButtonRight);
            var shiftDownButton = GetMiceJoystickButton("Shift Down", InputMapping.P2ButtonDown);
            var shiftUpButton = GetMiceJoystickButton("Shift Up", InputMapping.P2ButtonUp);
            var wheelAxis = GetMiceJoystickAxis("Wheel Axis", AnalogType.Wheel, InputMapping.Analog0);
            var gasAxis = GetMiceJoystickAxis("Gas", AnalogType.Gas, InputMapping.Analog2);
            var brakeAxis = GetMiceJoystickAxis("Brake", AnalogType.Brake, InputMapping.Analog4);

            var wheelDeviceName = GetMiceDirectInputDeviceName(wheelAxis);
            if (string.IsNullOrWhiteSpace(wheelDeviceName))
                wheelDeviceName = GetMiceDirectInputDeviceName(startButton, viewChangeButton, menuUpButton, menuDownButton, menuLeftButton, menuRightButton, testButton, serviceButton, coinButton, shiftDownButton, shiftUpButton);

            var pedalsDeviceName = GetMiceDirectInputDeviceName(gasAxis, brakeAxis);
            if (string.Equals(pedalsDeviceName, wheelDeviceName, StringComparison.OrdinalIgnoreCase))
                pedalsDeviceName = string.Empty;

            var shifterDeviceName = GetMiceDirectInputDeviceName(shiftDownButton, shiftUpButton);
            if (string.Equals(shifterDeviceName, wheelDeviceName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(shifterDeviceName, pedalsDeviceName, StringComparison.OrdinalIgnoreCase))
            {
                shifterDeviceName = string.Empty;
            }

            var configUpdates = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                {
                    "display", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "dipsw", "false" },
                        { "width", width.ToString() },
                        { "height", height.ToString() },
                        { "borderless", MiceBool(GetMiceBoolValue("Borderless", false)) },
                        { "fullscreen", MiceBool(!windowed) },
                        { "render_scale", GetMiceIntValue("RenderScale", 1).ToString() }
                    }
                },
                {
                    "network", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "enable", MiceBool(!offlineMode) },
                        { "redirect", networkRedirect },
                        { "router", networkRouter },
                        { "subnet", networkSubnet },
                        { "simulateNetwork", MiceBool(simulateNetwork) }
                    }
                },
                {
                    "sysconf", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "log_level", GetMiceIntValue("LogLevel", 3).ToString() },
                        { "dipsw", GetMiceTextValue("DipSwitch", "38") },
                        { "id5_chinese_language", MiceBool(GetMiceBoolValue("Chinese Localization", false)) },
                        { "region", GetLinuxLoaderRegionValue().ToString() },
                        { "keychip_serial", keychipSerial },
                        { "pcb_serial", GetMiceTextValue(new[] { "pcb_serial", "PcbSerial" }, "A80E-02A88888888") }
                    }
                },
                {
                    "Coins", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "freeplay", MiceBool(GetMiceBoolValue("FreePlay", true)) },
                        { "credit_rate", GetMiceIntValue("CreditRate", 1).ToString() },
                        { "start", GetMiceIntValue("CoinStart", 2).ToString() },
                        { "continues", GetMiceIntValue("CoinContinue", 2).ToString() },
                        { "card", GetMiceIntValue("CoinCard", 3).ToString() },
                        { "car", GetMiceIntValue("CoinCar", 3).ToString() }
                    }
                },
                {
                    "path", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "emulate_jvs", "true" },
                        { "sram_path", "kitten/sram.bin" },
                        { "eeprom_path", "kitten/eeprom.bin" }
                    }
                },
                {
                    "io3", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "test", GetMiceIntValue("TestKey", 0x70).ToString() },
                        { "service", GetMiceIntValue("ServiceKey", 0x71).ToString() },
                        { "coin", GetMiceIntValue("CoinKey", 0x72).ToString() },
                        { "mode", inputMode.ToString() },
                        { "restrict_", GetMiceIntValue("WheelRestrict", 128).ToString() }
                    }
                },
                {
                    "ffb", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "enable", MiceBool(GetMiceBoolValue("Enable FFB", true)) },
                        { "constantForceStrength", GetMiceIntValue("FFB Constant Force", 100).ToString() },
                        { "damperStrength", GetMiceIntValue("FFB Damper", 100).ToString() },
                        { "rumbleStrength", GetMiceIntValue("FFB Rumble", 100).ToString() },
                        { "rumbleDuration", GetMiceIntValue("FFB Rumble Duration", 100).ToString() },
                        { "baseDamperStrength", GetMiceIntValue("FFB Base Damper", 20).ToString() },
                        { "deadBand", GetMiceIntValue("FFB Dead Band", 20).ToString() }
                    }
                },
                {
                    "xinput", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "singleStickSteering", MiceBool(GetMiceBoolValue("singleStickSteering", true)) },
                        { "linearSteering", MiceBool(GetMiceBoolValue("linearSteering", true)) },
                        { "leftStickDeadzone", GetMiceIntValue("leftStickDeadzone", 7849).ToString() },
                        { "rightStickDeadzone", GetMiceIntValue("rightStickDeadzone", 8689).ToString() },
                        { "test", GetLinuxLoaderXInputButtonValue("Test", InputMapping.Test, 0).ToString() },
                        { "service", GetLinuxLoaderXInputButtonValue("Service", InputMapping.Service1, 0).ToString() },
                        { "coin", GetLinuxLoaderXInputButtonValue("Coin", InputMapping.Coin1, 0).ToString() },
                        { "up", GetLinuxLoaderXInputButtonValue("Menu Up", InputMapping.P1ButtonUp, 1).ToString() },
                        { "down", GetLinuxLoaderXInputButtonValue("Menu Down", InputMapping.P1ButtonDown, 2).ToString() },
                        { "left", GetLinuxLoaderXInputButtonValue("Menu Left", InputMapping.P1ButtonLeft, 4).ToString() },
                        { "right", GetLinuxLoaderXInputButtonValue("Menu Right", InputMapping.P1ButtonRight, 8).ToString() },
                        { "start", GetLinuxLoaderXInputButtonValue("Start", InputMapping.P1ButtonStart, 4112).ToString() },
                        { "viewChg", GetLinuxLoaderXInputButtonValue("View Change", InputMapping.P1Button1, 8224).ToString() },
                        { "shiftDn", GetLinuxLoaderXInputButtonValue("Shift Down", InputMapping.P2ButtonDown, 33024).ToString() },
                        { "shiftUp", GetLinuxLoaderXInputButtonValue("Shift Up", InputMapping.P2ButtonUp, 16896).ToString() },
                        { "wheelAxis", GetLinuxLoaderXInputAxisValue("Wheel Axis", AnalogType.Wheel, InputMapping.Analog0, "LX") },
                        { "accelAxis", GetLinuxLoaderXInputAxisValue("Gas", AnalogType.Gas, InputMapping.Analog2, "RT") },
                        { "brakeAxis", GetLinuxLoaderXInputAxisValue("Brake", AnalogType.Brake, InputMapping.Analog4, "LT") },
                        { "reverseWheelAxis", MiceBool(GetLinuxLoaderXInputAxisReverse("Wheel Axis", AnalogType.Wheel, InputMapping.Analog0, false)) },
                        { "reverseAccelAxis", MiceBool(GetLinuxLoaderXInputAxisReverse("Gas", AnalogType.Gas, InputMapping.Analog2, false)) },
                        { "reverseBrakeAxis", MiceBool(GetLinuxLoaderXInputAxisReverse("Brake", AnalogType.Brake, InputMapping.Analog4, false)) }
                    }
                },
                {
                    "dinput", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "deviceName", wheelDeviceName },
                        { "pedalsName", pedalsDeviceName },
                        { "shifterName", shifterDeviceName },
                        { "wheelAxis", GetMiceDirectInputAxisValue("Wheel Axis", AnalogType.Wheel, InputMapping.Analog0, "X") },
                        { "brakeAxis", GetMiceDirectInputAxisValue("Brake", AnalogType.Brake, InputMapping.Analog4, "RZ") },
                        { "accelAxis", GetMiceDirectInputAxisValue("Gas", AnalogType.Gas, InputMapping.Analog2, "Y") },
                        { "brakeButton", "0" },
                        { "accelButton", "0" },
                        { "brakeAxisMinus", MiceBool(GetMiceDirectInputAxisIsMinus("Brake", AnalogType.Brake, InputMapping.Analog4, false)) },
                        { "accelAxisMinus", MiceBool(GetMiceDirectInputAxisIsMinus("Gas", AnalogType.Gas, InputMapping.Analog2, false)) },
                        { "brakeFullAxis", "true" },
                        { "accelFullAxis", "true" },
                        { "test", GetMiceDirectInputButtonValue("Test", InputMapping.Test, 0).ToString() },
                        { "service", GetMiceDirectInputButtonValue("Service", InputMapping.Service1, 0).ToString() },
                        { "coin", GetMiceDirectInputButtonValue("Coin", InputMapping.Coin1, 0).ToString() },
                        { "up", GetMiceDirectInputButtonValue("Menu Up", InputMapping.P1ButtonUp, 0).ToString() },
                        { "down", GetMiceDirectInputButtonValue("Menu Down", InputMapping.P1ButtonDown, 0).ToString() },
                        { "left", GetMiceDirectInputButtonValue("Menu Left", InputMapping.P1ButtonLeft, 0).ToString() },
                        { "right", GetMiceDirectInputButtonValue("Menu Right", InputMapping.P1ButtonRight, 0).ToString() },
                        { "start", GetMiceDirectInputButtonValue("Start", InputMapping.P1ButtonStart, 5).ToString() },
                        { "viewChg", GetMiceDirectInputButtonValue("View Change", InputMapping.P1Button1, 6).ToString() },
                        { "shiftDn", GetMiceDirectInputButtonValue("Shift Down", InputMapping.P2ButtonDown, 8).ToString() },
                        { "shiftUp", GetMiceDirectInputButtonValue("Shift Up", InputMapping.P2ButtonUp, 9).ToString() },
                        { "reverseWheelAxis", MiceBool(GetMiceDirectInputAxisIsMinus("Wheel Axis", AnalogType.Wheel, InputMapping.Analog0, false)) },
                        { "reverseAccelAxis", MiceBool(GetMiceDirectInputAxisReverse("Gas", AnalogType.Gas, InputMapping.Analog2, false)) },
                        { "reverseBrakeAxis", MiceBool(GetMiceDirectInputAxisReverse("Brake", AnalogType.Brake, InputMapping.Analog4, false)) }
                    }
                }
            };

            var config = new StringBuilder();
            config.AppendLine("[display]");
            config.AppendLine("dipsw = false");
            config.AppendLine($"width = {width}");
            config.AppendLine($"height = {height}");
            config.AppendLine($"borderless = {MiceBool(GetMiceBoolValue("Borderless", false))}");
            config.AppendLine($"fullscreen = {MiceBool(!windowed)}");
            config.AppendLine($"render_scale = {GetMiceIntValue("RenderScale", 1)}");
            config.AppendLine();
            config.AppendLine("[network]");
            config.AppendLine($"enable = {MiceBool(!offlineMode)}");
            config.AppendLine($"redirect = {networkRedirect}");
            config.AppendLine($"router = {networkRouter}");
            config.AppendLine($"subnet = {networkSubnet}");
            config.AppendLine($"simulateNetwork = {MiceBool(simulateNetwork)}");
            config.AppendLine();
            config.AppendLine("[sysconf]");
            config.AppendLine($"log_level = {GetMiceIntValue("LogLevel", 3)}");
            config.AppendLine($"dipsw = {GetMiceTextValue("DipSwitch", "38")}");
            config.AppendLine($"id5_chinese_language = {MiceBool(GetMiceBoolValue("Chinese Localization", false))}");
            config.AppendLine($"region = {GetLinuxLoaderRegionValue()}");
            config.AppendLine($"keychip_serial = {keychipSerial}");
            config.AppendLine($"pcb_serial = {GetMiceTextValue(new[] { "pcb_serial", "PcbSerial" }, "A80E-02A88888888")}");
            config.AppendLine();
            config.AppendLine("[Coins]");
            config.AppendLine($"freeplay = {MiceBool(GetMiceBoolValue("FreePlay", true))}");
            config.AppendLine($"credit_rate = {GetMiceIntValue("CreditRate", 1)}");
            config.AppendLine($"start = {GetMiceIntValue("CoinStart", 2)}");
            config.AppendLine($"continues = {GetMiceIntValue("CoinContinue", 2)}");
            config.AppendLine($"card = {GetMiceIntValue("CoinCard", 3)}");
            config.AppendLine($"car = {GetMiceIntValue("CoinCar", 3)}");
            config.AppendLine();
            config.AppendLine("[path]");
            config.AppendLine("emulate_jvs = true");
            config.AppendLine("sram_path = kitten/sram.bin");
            config.AppendLine("eeprom_path = kitten/eeprom.bin");
            config.AppendLine();
            config.AppendLine("[io3]");
            config.AppendLine($"test = {GetMiceIntValue("TestKey", 0x70)}");
            config.AppendLine($"service = {GetMiceIntValue("ServiceKey", 0x71)}");
            config.AppendLine($"coin = {GetMiceIntValue("CoinKey", 0x72)}");
            config.AppendLine($"mode = {inputMode}");
            config.AppendLine($"restrict_ = {GetMiceIntValue("WheelRestrict", 128)}");
            config.AppendLine();
            config.AppendLine("[ffb]");
            config.AppendLine($"enable = {MiceBool(GetMiceBoolValue("Enable FFB", true))}");
            config.AppendLine($"constantForceStrength = {GetMiceIntValue("FFB Constant Force", 100)}");
            config.AppendLine($"damperStrength = {GetMiceIntValue("FFB Damper", 100)}");
            config.AppendLine($"rumbleStrength = {GetMiceIntValue("FFB Rumble", 100)}");
            config.AppendLine($"rumbleDuration = {GetMiceIntValue("FFB Rumble Duration", 100)}");
            config.AppendLine($"baseDamperStrength = {GetMiceIntValue("FFB Base Damper", 20)}");
            config.AppendLine($"deadBand = {GetMiceIntValue("FFB Dead Band", 20)}");
            config.AppendLine();
            config.AppendLine("[xinput]");
            foreach (var value in configUpdates["xinput"])
                config.AppendLine($"{value.Key} = {value.Value}");
            config.AppendLine();
            config.AppendLine("[dinput]");
            foreach (var value in configUpdates["dinput"])
                config.AppendLine($"{value.Key} = {value.Value}");

            WriteMiceToolsIniFile(Path.Combine(kittenDir, "config.ini"), config.ToString(), configUpdates);
        }

        public void RunAndWait(string loaderExe, string daemonPath)
        {
            ProcessStartInfo info = new ProcessStartInfo(loaderExe, daemonPath);
            if (_gameProfile.EmulationProfile == EmulationProfile.ALLSSWDC ||
            _gameProfile.EmulationProfile == EmulationProfile.IDZ ||
            _gameProfile.EmulationProfile == EmulationProfile.ALLSSCHRONO ||
            _gameProfile.EmulationProfile == EmulationProfile.NxL2 ||
            _gameProfile.EmulationProfile == EmulationProfile.RawThrillsFNF ||
            _gameProfile.EmulationProfile == EmulationProfile.ALLSHOTDSD ||
            _gameProfile.EmulationProfile == EmulationProfile.ALLSFGO ||
            _gameProfile.EmulationProfile == EmulationProfile.TimeCrisis5 ||
            _gameProfile.EmulationProfile == EmulationProfile.JojoLastSurvivor ||
            _gameProfile.EmulationProfile == EmulationProfile.ALLSIDTA ||
            _gameProfile.EmulationProfile == EmulationProfile.SegaOlympic2020)
            {
                try
                {
                    info.UseShellExecute = false;
                    info.EnvironmentVariables.Add("OPENSSL_ia32cap", ":~0x20000000");
                }
                catch
                {
                    // Already added
                }
            }

            // This will not work for exes (like amdaemon) that need UseShellExecute = false... Thanks MS!
            info.WindowStyle = _gameRunning._launchSecondExecutableMinimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal;
            _ = Process.Start(info);
            Thread.Sleep(1000);
        }

        public void CreateGameProcess(string loaderExe, string loaderDll, System.Windows.Controls.TextBox textBoxConsole, bool runEmuOnly, bool cmdLaunch)
        {
            if (_gameProfile.EmulationProfile == EmulationProfile.SegaToolsIDZ)
            {
                AllocConsole();
            }
            var gameThread = new Thread(() =>
            {
                var windowed = _gameProfile.ConfigValues.Any(x => x.FieldName == "Windowed" && x.FieldValue == "1") || _gameProfile.ConfigValues.Any(x => x.FieldName == "DisplayMode" && x.FieldValue == "Windowed");
                var fullscreen = _gameProfile.ConfigValues.Any(x => x.FieldName == "Windowed" && x.FieldValue == "0") || _gameProfile.ConfigValues.Any(x => x.FieldName == "DisplayMode" && x.FieldValue == "Fullscreen");
                var width = _gameProfile.ConfigValues.FirstOrDefault(x => x.FieldName == "ResolutionWidth");
                var height = _gameProfile.ConfigValues.FirstOrDefault(x => x.FieldName == "ResolutionHeight");
                var region = _gameProfile.ConfigValues.FirstOrDefault(x => x.FieldName == "Region");
                var msaaLevel = _gameProfile.ConfigValues.FirstOrDefault(x => x.FieldName == "MSAA Level");

                var custom = string.Empty;
                if (!string.IsNullOrEmpty(_gameProfile.CustomArguments))
                {
                    custom = _gameProfile.CustomArguments;
                }

                var extra_xml = string.Empty;
                if (!string.IsNullOrEmpty(_gameProfile.ExtraParameters))
                {
                    extra_xml = _gameProfile.ExtraParameters;
                }

                // TODO: move to XML
                var extra = string.Empty;
                switch (_gameProfile.EmulationProfile)
                {
                    case EmulationProfile.AfterBurnerClimax:
                        extra = fullscreen ? "-full " : string.Empty;
                        break;
                    case EmulationProfile.TaitoTypeXBattleGear:
                        extra = fullscreen ? "_MTS_FULL_SCREEN_ " : string.Empty;
                        break;
                    case EmulationProfile.NamcoMachStorm:
                        extra = fullscreen ? "-fullscreen " : string.Empty;
                        break;
                    case EmulationProfile.NamcoPokken:
                        if (width != null && short.TryParse(width.FieldValue, out var _width) &&
                            height != null && short.TryParse(height.FieldValue, out var _height))
                        {
                            extra = $"\"screen_width={_width}" + " " +
                                           $"screen_height={_height}\"";
                        }
                        break;
                    case EmulationProfile.GuiltyGearRE2:
                        var englishHack = (_gameProfile.ConfigValues.Any(x => x.FieldName == "EnglishHack" && x.FieldValue == "1"));
                        extra = $"\"-SEEKFREELOADINGPCCONSOLE -LANGUAGE={(englishHack ? "ENG" : "JPN")} -NOHOMEDIR -NOSPLASH -NOWRITE -VSYNC -APM -PCTOC -AUTH\"";
                        if (width != null && short.TryParse(width.FieldValue, out var _widthGG) &&
                            height != null && short.TryParse(height.FieldValue, out var _heightGG))
                        {
                            extra += $"\"ResX={_widthGG} ResY={_heightGG}\"";
                        }
                        break;
                    case EmulationProfile.GuiltyGearAPM3:
                        var englishHackAPM3 = (_gameProfile.ConfigValues.Any(x => x.FieldName == "EnglishHack" && x.FieldValue == "1"));
                        extra = $"\"-SEEKFREELOADINGPCCONSOLE -LANGUAGE={(englishHackAPM3 ? "ENG" : "JPN")} -NOHOMEDIR -NOSPLASH -NOWRITE -VSYNC -APM3 -PCTOC -AUTH -TMSDir=.\"";
                        if (width != null && short.TryParse(width.FieldValue, out var _widthGGAPM3) &&
                            height != null && short.TryParse(height.FieldValue, out var _heightGGAPM3))
                        {
                            extra += $"\"-ResX={_widthGGAPM3} -ResY={_heightGGAPM3}\"";
                        }
                        if (_isTest)
                        {
                            extra += $"\"-TESTMODE\"";
                        }
                        break;
                    case EmulationProfile.SiN:
                        {
                            var name = _gameProfile.ConfigValues.FirstOrDefault(x => x.FieldName == "Name");

                            extra = "\"+cl_stereo 1 +enablevr 0 +timelimitenable 0 +timelimit 0 +public 1 +deathmatch 0 +coop 1 +hostname \"TeknoParrotGang\" +set noudp 0 +map BANK1 +name " + name.FieldValue + "\"";
                        }
                        break;
                    case EmulationProfile.ALLSSWDC:
                        {
                            extra = "-launch=MiniCabinet";
                        }
                        break;
                    case EmulationProfile.ALLSSCHRONO:
                        {
                            if (windowed)
                            {
                                extra += "\" -screen-quality Fantastic -screen-width 1920 -screen-height 1080 -screen-fullscreen 0\"";
                            }
                            else
                            {
                                extra += "\" -screen-quality Fantastic -screen-width 1920 -screen-height 1080 -screen-fullscreen 1\"";
                            }
                        }
                        break;
                }

                string gameArguments;

                if (_isTest)
                {
                    gameArguments = _gameProfile.TestMenuIsExecutable
                        ? $"\"{Path.Combine(Path.GetDirectoryName(_gameLocation) ?? throw new InvalidOperationException(), _gameProfile.TestMenuParameter)}\" {_gameProfile.TestMenuExtraParameters}"
                        : $"\"{_gameLocation}\" {_gameProfile.TestMenuParameter} {extra} {custom}";
                }
                else
                {
                    switch (_gameProfile.EmulatorType)
                    {
                        case EmulatorType.Lindbergh:
                            if (_gameProfile.EmulationProfile == EmulationProfile.Vf5Lindbergh
                                || _gameProfile.EmulationProfile == EmulationProfile.Vf5cLindbergh)
                            {
                                if (_gameProfile.ConfigValues.Any(x => x.FieldName == "VgaMode" && x.FieldValue == "1"))
                                    extra += $"-vga {(fullscreen ? "-fs" : string.Empty)}";
                                else
                                    extra += $"-wxga {(fullscreen ? "-fs" : string.Empty)}";
                            }

                            break;
                        //NOTE: heapsize, +set, game, and console are GoldSrc engine options, so they'll probably only work on CS:NEO.
                        case EmulatorType.N2:
                            extra = "-heapsize 131072 +set developer 1 -game czero -devel -nodb -console -noms";
                            break;
                    }

                    gameArguments = $"\"{_gameLocation}\" {extra} {custom} {extra_xml}";
                }

                if (_gameProfile.ResetHint)
                {
                    var hintPath = Path.Combine(Path.GetDirectoryName(_gameProfile.GamePath), "hints.dat");
                    if (File.Exists(hintPath))
                    {
                        File.Delete(hintPath);
                    }
                }

                if (_gameProfile.GameNameInternal == "Magical Beat")
                {
                    if (File.Exists(Path.GetDirectoryName(_gameLocation) + "\\settings.ini"))
                    {
                        if (windowed)
                        {
                            string settings = File.ReadAllText(Path.GetDirectoryName(_gameLocation) + "\\settings.ini");
                            settings = settings.Replace("FULLSCREEN=1", "FULLSCREEN=0");
                            File.WriteAllText(Path.GetDirectoryName(_gameLocation) + "\\settings.ini", settings);
                        }
                        else
                        {
                            string settings = File.ReadAllText(Path.GetDirectoryName(_gameLocation) + "\\settings.ini");
                            settings = settings.Replace("FULLSCREEN=0", "FULLSCREEN=1");
                            File.WriteAllText(Path.GetDirectoryName(_gameLocation) + "\\settings.ini", settings);
                        }
                    }
                }

                if (_gameProfile.GameNameInternal == "Operation G.H.O.S.T.")
                {
                    if (File.Exists(Path.GetDirectoryName(_gameLocation) + "\\gs2.ini"))
                    {
                        if (windowed)
                        {
                            string settings = File.ReadAllText(Path.GetDirectoryName(_gameLocation) + "\\gs2.ini");
                            settings = settings.Replace("FullScreen=1", "FullScreen=0");
                            File.WriteAllText(Path.GetDirectoryName(_gameLocation) + "\\gs2.ini", settings);
                        }
                        else
                        {
                            string settings = File.ReadAllText(Path.GetDirectoryName(_gameLocation) + "\\gs2.ini");
                            settings = settings.Replace("FullScreen=0", "FullScreen=1");
                            File.WriteAllText(Path.GetDirectoryName(_gameLocation) + "\\gs2.ini", settings);
                        }
                    }
                }

                // Set DPI aware compatibility flag via registry to avoid awkward scaling on 4k displays or laptops etc
                // also, check so we don't add elf files to the registry as thats kinda pointless
                if (_gameProfile.EmulatorType != EmulatorType.ElfLdr2 &&
                    _gameProfile.EmulatorType != EmulatorType.Lindbergh &&
                    _gameProfile.EmulatorType != EmulatorType.LinuxLoader)
                {
                    GameRunningCode.Utilities.GameRunningUtils.SetDPIAwareRegistryValue(_gameLocation);
                }
                GameRunningCode.Utilities.GameRunningUtils.SetDPIAwareRegistryValue(Path.GetFullPath(loaderExe));

                bool isElfldr2x64 = _gameProfile.EmulatorType == EmulatorType.ElfLdr2 &&
                    (loaderExe.IndexOf("x64", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     loaderExe.IndexOf("_64", StringComparison.OrdinalIgnoreCase) >= 0);

                ProcessStartInfo info;
                var miceSidecarProcesses = new List<MiceToolsSidecarProcess>();

                if (_gameProfile.EmulationProfile == EmulationProfile.SegaToolsIDZ)
                {
                    info = new ProcessStartInfo(loaderExe, $" -d -k {loaderDll}.dll {Path.GetFileName(_gameProfile.GamePath)}");
                    info.UseShellExecute = false;
                    info.WorkingDirectory = Path.GetDirectoryName(_gameLocation) ?? throw new InvalidOperationException();
                }
                else if (_gameProfile.EmulatorType == EmulatorType.MiceTools)
                {
                    var gameDir = Path.GetDirectoryName(_gameLocation) ?? throw new InvalidOperationException();
                    var gameExe = Path.GetFileName(_gameLocation);
                    var launchServerBox = GetMiceBoolValue("Launch ServerBox", false);
                    var miceLoaderExe = PrepareMiceToolsBinaries(loaderExe, gameDir);
                    WriteMiceToolsConfigFiles(gameDir, gameExe, windowed);
                    miceSidecarProcesses = StartMiceToolsInitialDSidecarProcesses(miceLoaderExe, gameDir, launchServerBox, textBoxConsole);

                    var miceParameters = new List<string>
                    {
                        "-b",
                        $"\"{gameExe}\"",
                        "-p"
                    };

                    if (_isTest)
                    {
                        miceParameters.Add(string.IsNullOrWhiteSpace(_gameProfile.TestMenuParameter) ? "-t" : _gameProfile.TestMenuParameter);
                    }

                    if (!string.IsNullOrWhiteSpace(custom))
                    {
                        miceParameters.Add(custom);
                    }

                    if (!string.IsNullOrWhiteSpace(extra_xml))
                    {
                        miceParameters.Add(extra_xml);
                    }

                    info = new ProcessStartInfo(miceLoaderExe, string.Join(" ", miceParameters));
                    info.UseShellExecute = false;
                    info.WorkingDirectory = gameDir;
                }
                else if (_gameProfile.EmulatorType == EmulatorType.LinuxLoader)
                {
                    var gameDir = Path.GetDirectoryName(_gameLocation) ?? throw new InvalidOperationException();
                    var gameElf = Path.GetFileName(_gameLocation);
                    var launchServerBox = GetMiceBoolValue("Launch ServerBox", false);
                    WriteLinuxLoaderConfigFile(gameDir);

                    var picoProcess = StartLinuxLoaderPicodaemonProcess(loaderExe, gameDir, textBoxConsole);
                    if (picoProcess != null)
                        miceSidecarProcesses.Add(picoProcess);

                    if (launchServerBox)
                    {
                        var serverBoxProcess = StartLinuxLoaderServerBoxProcess(loaderExe, textBoxConsole);
                        if (serverBoxProcess != null)
                            miceSidecarProcesses.Add(serverBoxProcess);
                    }

                    var linuxLoaderParameters = new List<string>
                    {
                        "-b",
                        $"\"{gameElf}\""
                    };

                    if (_isTest)
                    {
                        linuxLoaderParameters.Add(string.IsNullOrWhiteSpace(_gameProfile.TestMenuParameter) ? "-t" : _gameProfile.TestMenuParameter);
                    }

                    if (!string.IsNullOrWhiteSpace(custom))
                    {
                        linuxLoaderParameters.Add(custom);
                    }

                    if (!string.IsNullOrWhiteSpace(extra_xml))
                    {
                        linuxLoaderParameters.Add(extra_xml);
                    }

                    info = new ProcessStartInfo(Path.GetFullPath(loaderExe), string.Join(" ", linuxLoaderParameters));
                    info.UseShellExecute = false;
                    info.WorkingDirectory = gameDir;
                }
                else if (_gameProfile.EmulatorType == EmulatorType.Dolphin)
                {
                    var parameters = new List<string>();

                    if (_gameProfile.ProfileName == "tatsuvscap")
                    {
                        // Dolphin.exe -b -n 0000000100000002
                        parameters.Add("-b");
                        parameters.Add("-n 0000000100000002");

                        ConfigureDolphinIni(true);
                    }
                    else
                    {
                        ConfigureDolphinIni(false);

                        if (Lazydata.ParrotData.HideDolphinGUI)
                        {
                            // -b (batch) to hide ui, which in turn requires -e to specify the game
                            parameters.Add("-b");
                            parameters.Add("-e");
                        }

                        // Important, game path needs to be after -e (executable)
                        parameters.Add($"\"{_gameProfile.GamePath}\"");
                    }

                    if (!windowed)
                    {
                        parameters.Add("--config");
                        parameters.Add("\"Dolphin.Display.Fullscreen=True\"");
                    }

                    var dolphinParameters = string.Join(" ", parameters);

                    info = new ProcessStartInfo(@".\CrediarDolphin\Dolphin.exe", dolphinParameters);
                    info.UseShellExecute = false;
                    info.WorkingDirectory = Path.Combine(Directory.GetCurrentDirectory(), "CrediarDolphin") ?? throw new InvalidOperationException();
                }
                else if (_gameProfile.EmulatorType == EmulatorType.Play)
                {
                    // Get the game directory path
                    string gamePath = Path.GetDirectoryName(_gameLocation);

                    // Path to the Play config file
                    string configPath = Path.Combine(".", "Play", "TeknoParrot", "Documents", "Play Data Files", "config.xml");
                    var configDirectory = Path.GetDirectoryName(configPath);
                    if (!Directory.Exists(configDirectory))
                    {
                        Directory.CreateDirectory(configDirectory);
                    }


                    string sys256CabId = "1";
                    if (_gameProfile.ConfigValues.Any(x => x.FieldName == "Cabinet Id" && x.FieldValue == "2"))
                    {
                        sys256CabId = "2";
                    }

                    try
                    {
                        var configValues = new Dictionary<string, (string type, string value)>
                        {
                            ["ps2.arcaderoms.directory"] = ("path", gamePath),
                            ["video.gshandler"] = ("integer", GetGraphicsBackendValue()),
                            ["renderer.opengl.resfactor"] = ("integer", GetResolutionFactorValue()),
                            ["sys256.cabinet.linkid"] = ("integer", sys256CabId)
                        };

                        CreateOrUpdatePlayConfig(configPath, configValues);
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine($"Error updating Play config: {ex.Message}\n");
                        textBoxConsole.Dispatcher.Invoke(() => textBoxConsole.AppendText($"Error updating Play config: {ex.Message}\n"),
                            DispatcherPriority.Background);
                    }
                    var parameters = new List<string>();

                    // Important, game path needs to be after -e (executable)
                    parameters.Add($"--arcade {_gameProfile.ProfileName}");

                    if (!windowed)
                    {
                        parameters.Add("--fullscreen");
                    }

                    var playParameters = string.Join(" ", parameters);

                    info = new ProcessStartInfo(@".\Play\Play.exe", playParameters);
                    info.UseShellExecute = false;
                    info.WorkingDirectory = Path.Combine(Directory.GetCurrentDirectory(), "Play") ?? throw new InvalidOperationException();
                }
                else if (_gameProfile.EmulatorType == EmulatorType.pcsx2x6)
                {
                    // Get the game directory path
                    string gamePath = Path.GetDirectoryName(_gameLocation);
                    string configPath = Path.Combine(Directory.GetCurrentDirectory(), "pcsx2x6", "TeknoParrot", "inis", "PCSX2.ini");

                    try
                    {
                        var hideCursor = _gameProfile.ConfigValues.FirstOrDefault(x => x.FieldName == "HideCursor")?.FieldValue == "1";
                        var configValues = new Dictionary<string, string>
                        {
                            ["Renderer"] = GetGraphicsBackendValuepcsx2x6(),
                            ["upscale_multiplier"] = GetResolutionFactorValuepcsx2x6(),
                            ["HideMouseCursor"] = hideCursor ? "true" : "false",
                            ["StartFullscreen"] = windowed ? "false" : "true",
                        };

                        CreateOrUpdatePcsx2x6Config(configPath, configValues);
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine($"Error updating pcsx2x6 config: {ex.Message}\n");
                        textBoxConsole.Dispatcher.Invoke(() => textBoxConsole.AppendText($"Error updating pcsx2x6 config: {ex.Message}\n"),
                            DispatcherPriority.Background);
                    }
                    var parameters = new List<string>();

                    parameters.Add($"{_gameProfile.GamePath}");

                    if (!windowed)
                    {
                        parameters.Add("-fullscreen");
                    }

                    parameters.Add("-batch");
                    parameters.Add("-nogui");

                    var pcsx2x6Parameters = string.Join(" ", parameters);
                    if (_gameProfile.ConfigValues.Any(x => x.FieldName == "UseAVX2" && x.FieldValue == "1"))
                    {
                        info = new ProcessStartInfo(@".\pcsx2x6\pcsx2-qtx64-avx2.exe", pcsx2x6Parameters);
                    }
                    else
                    {
                        info = new ProcessStartInfo(@".\pcsx2x6\pcsx2-qtx64.exe", pcsx2x6Parameters);
                    }
                    info.UseShellExecute = false;
                    info.WorkingDirectory = Path.Combine(Directory.GetCurrentDirectory(), "pcsx2x6") ?? throw new InvalidOperationException();
                }
                else if (_gameProfile.EmulatorType == EmulatorType.RPCS3)
                {
                    // Configure RPCS3 before launching
                    ConfigureRPCS3(windowed);

                    var parameters = new List<string>();
                    parameters.Add($"--no-gui");
                    parameters.Add($"--allow-any-location");
                    if (!windowed)
                    {
                        parameters.Add("--fullscreen");
                    }
                    var workDir = Path.Combine(Directory.GetCurrentDirectory(), "RPCS3"); //, _gameProfile.ProfileName);
                    //parameters.Add($"--config \"{workDir}\"");
                    parameters.Add($"\"{_gameProfile.GamePath}\"");
                    var rpcs3Parameters = string.Join(" ", parameters);
                    info = new ProcessStartInfo(@".\RPCS3\rpcs3.exe", rpcs3Parameters);
                    info.UseShellExecute = false;
                    info.WorkingDirectory = workDir ?? throw new InvalidOperationException();
                }
                else if (_gameProfile.EmulatorType == EmulatorType.cxbxr)
                {
                    ConfigureCxbxr();

                    var parameters = new List<string>();
                    if (!windowed)
                    {
                        parameters.Add("/fs");
                    }
                    else
                    {
                        parameters.Add("/win");
                    }
                    var workDir = Path.Combine(Directory.GetCurrentDirectory(), "cxbxr"); //, _gameProfile.ProfileName);
                    //parameters.Add($"--config \"{workDir}\"");
                    parameters.Add($"/load \"{_gameProfile.GamePath}\" /chihiro");
                    var cxbxrParameters = string.Join(" ", parameters);
                    info = new ProcessStartInfo(Path.Combine(workDir, "cxbxr-ldr.exe"), cxbxrParameters);
                    info.UseShellExecute = false;
                    info.WorkingDirectory = workDir ?? throw new InvalidOperationException();
                }
                else
                {
                    var exePath = isElfldr2x64 ? Path.GetFullPath(loaderExe) : loaderExe;
                    info = new ProcessStartInfo(exePath, $"{loaderDll} {gameArguments}");
                }

                if (_gameProfile.EmulationProfile == EmulationProfile.APM3Direct && _isTest)
                {
                    if (isElfldr2x64) Environment.SetEnvironmentVariable("TP_DIRECTHOOK", "1");
                    else info.EnvironmentVariables.Add("TP_DIRECTHOOK", "1");
                }

                if (_gameProfile.UseRemoteThread)
                {
                    if (isElfldr2x64) Environment.SetEnvironmentVariable("TP_REMOTETHREAD", "1");
                    else info.EnvironmentVariables.Add("TP_REMOTETHREAD", "1");
                }

                if (_gameProfile.msysType > 0)
                {
                    if (isElfldr2x64) Environment.SetEnvironmentVariable("tp_msysType", _gameProfile.msysType.ToString());
                    else info.EnvironmentVariables.Add("tp_msysType", _gameProfile.msysType.ToString());
                }

                if (_gameProfile.EmulatorType == EmulatorType.N2 || _gameProfile.EmulatorType == EmulatorType.ElfLdr2)
                {
                    info.WorkingDirectory =
                        Path.GetDirectoryName(_gameLocation) ?? throw new InvalidOperationException();

                    if (isElfldr2x64)
                    {
                        // Launch x64 ElfLdr2 via ShellExecute to avoid WoW64 CreateProcess issues.
                        // Environment variables are set on the current process and inherited by the child.
                        info.UseShellExecute = false;
                        Environment.SetEnvironmentVariable("tp_windowed", windowed ? "1" : "0");
                        Environment.SetEnvironmentVariable("TP_LOGTOFILE", Lazydata.ParrotData.Elfldr2LogToFile ? "1" : "0");
                        if (Lazydata.ParrotData.Elfldr2NetworkAdapterName != "")
                            Environment.SetEnvironmentVariable("TP_ETH", Lazydata.ParrotData.Elfldr2NetworkAdapterName);
                        if (msaaLevel != null)
                            Environment.SetEnvironmentVariable("TP_MSAA", msaaLevel.FieldValue);
                        if (_gameProfile.ProfileName == "TankTankTank")
                            Environment.SetEnvironmentVariable("TP_NUSOUND", "1");
                        if (_gameProfile.EmulationProfile == EmulationProfile.Vt3Lindbergh)
                            Environment.SetEnvironmentVariable("TEA_DIR", Directory.GetParent(Path.GetDirectoryName(_gameLocation)) + "\\");
                        if (_gameProfile.EmulationProfile == EmulationProfile.SegaJvsLetsGoJungle)
                            Environment.SetEnvironmentVariable("TEA_DIR", Path.GetDirectoryName(_gameLocation) + "\\");
                    }
                    else
                    {
                        info.UseShellExecute = false;
                        info.EnvironmentVariables.Add("tp_windowed", windowed ? "1" : "0");
                        info.EnvironmentVariables.Add("TP_LOGTOFILE", Lazydata.ParrotData.Elfldr2LogToFile ? "1" : "0");
                        if (Lazydata.ParrotData.Elfldr2NetworkAdapterName != "")
                            info.EnvironmentVariables.Add("TP_ETH", Lazydata.ParrotData.Elfldr2NetworkAdapterName);
                        if (msaaLevel != null)
                            info.EnvironmentVariables.Add("TP_MSAA", msaaLevel.FieldValue);
                        if (_gameProfile.ProfileName == "TankTankTank")
                            info.EnvironmentVariables.Add("TP_NUSOUND", "1");
                        if (_gameProfile.EmulationProfile == EmulationProfile.Vt3Lindbergh)
                            info.EnvironmentVariables.Add("TEA_DIR", Directory.GetParent(Path.GetDirectoryName(_gameLocation)) + "\\");
                        if (_gameProfile.EmulationProfile == EmulationProfile.SegaJvsLetsGoJungle)
                            info.EnvironmentVariables.Add("TEA_DIR", Path.GetDirectoryName(_gameLocation) + "\\");
                    }
                }

                if (_gameProfile.EmulatorType == EmulatorType.Lindbergh)
                {
                    if (windowed)
                        info.EnvironmentVariables.Add("tp_windowed", "1");

                    if (_gameProfile.EmulationProfile == EmulationProfile.SegaInitialDLindbergh
                        || _gameProfile.EmulationProfile == EmulationProfile.Vf5Lindbergh
                        || _gameProfile.EmulationProfile == EmulationProfile.Vf5cLindbergh
                        || _gameProfile.EmulationProfile == EmulationProfile.SegaRtv
                        || _gameProfile.EmulationProfile == EmulationProfile.SegaJvsLetsGoJungle
                        || _gameProfile.EmulationProfile == EmulationProfile.Rambo
                        || _gameProfile.EmulationProfile == EmulationProfile.TooSpicy
                        || _gameProfile.EmulationProfile == EmulationProfile.SegaRTuned
                        || _gameProfile.EmulationProfile == EmulationProfile.GSEVO
                        || _gameProfile.EmulationProfile == EmulationProfile.HummerExtreme)
                    {
                        info.EnvironmentVariables.Add("TEA_DIR", Path.GetDirectoryName(_gameLocation) + "\\");
                    }
                    else if (_gameProfile.EmulationProfile == EmulationProfile.Vt3Lindbergh)
                    {
                        info.EnvironmentVariables.Add("TEA_DIR",
                            Directory.GetParent(Path.GetDirectoryName(_gameLocation)) + "\\");
                    }

                    if (_gameProfile.ConfigValues.Any(x => x.FieldName == "EnableAmdFix" && x.FieldValue == "1"))
                    {
                        info.EnvironmentVariables.Add("tp_AMDCGGL", "1");

                        if (_gameProfile.EmulationProfile == EmulationProfile.SegaInitialDLindbergh)
                        {
                            info.EnvironmentVariables.Add("tp_D4AMDFix", "1");
                        }
                    }

                    info.EnvironmentVariables.Add("REGAL_LOAD_GL", "opengl32.dll");

                    info.WorkingDirectory =
                        Path.GetDirectoryName(_gameLocation) ?? throw new InvalidOperationException();
                    info.UseShellExecute = false;
                }
                else
                {
                    if (!isElfldr2x64)
                        info.UseShellExecute = false;
                }

                if (_gameProfile.EmulationProfile == EmulationProfile.SegaToolsIDZ)
                {
                    //aaaaa

                    SetConsoleTitle("TeknoParrot SegaTools Support");
                    string gameDir = Path.GetDirectoryName(_gameProfile.GamePath);
                    //check for DEVICE folder
                    if (Directory.Exists(gameDir + "\\DEVICE"))
                    {
                        File.Copy(".\\SegaTools\\DEVICE\\billing.pub", gameDir + "\\DEVICE\\billing.pub", true);
                        File.Copy(".\\SegaTools\\DEVICE\\ca.crt", gameDir + "\\DEVICE\\ca.crt", true);
                    }
                    else
                    {
                        Directory.CreateDirectory(gameDir + "\\DEVICE");
                        File.Copy(".\\SegaTools\\DEVICE\\billing.pub", gameDir + "\\DEVICE\\billing.pub");
                        File.Copy(".\\SegaTools\\DEVICE\\ca.crt", gameDir + "\\DEVICE\\ca.crt");
                    }

                    //gen segatools.ini

                    //converts class data to segatools config file
                    string fileOutput;
                    string amfsDir;
                    //idzv1 amfs dir is DIFFERENT TO v2 ergh

                    if (_gameProfile.GameNameInternal.Contains("ver.2"))
                    {
                        amfsDir = Directory.GetParent(gameDir).FullName;
                    }
                    else
                    {
                        amfsDir = Directory.GetParent(Directory.GetParent(gameDir).FullName).FullName;
                    }
                    amfsDir += "\\amfs";
                    fileOutput = "[vfs]\namfs=" + amfsDir + "\nappdata=" + (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) + "\\TeknoParrot\\IDZ\\") + "\n\n[dns]\ndefault=" +
                                 _gameProfile.ConfigValues.Find(x => x.FieldName.Equals("NetworkAdapterIP")).FieldValue + "\n\n[ds]\nregion";
                    if (_gameProfile.ConfigValues.Find(x => x.FieldName.Equals("ExportRegion")).FieldValue == "true" || _gameProfile.ConfigValues.Find(x => x.FieldName.Equals("ExportRegion")).FieldValue == "1")
                    {
                        fileOutput += "=4";
                    }
                    else
                    {
                        fileOutput += "=1";
                    }

                    if (_gameProfile.GameNameInternal.Contains("ver.2"))
                    {
                        fileOutput += "\n\n[aime]\naimeGen=1\nfelicaGen=0";
                    }
                    fileOutput += "\n\n[netenv]";
                    if (_gameProfile.ConfigValues.Find(x => x.FieldName.Contains("EnableNetenv")).FieldValue == "true" || _gameProfile.ConfigValues.Find(x => x.FieldName.Contains("EnableNetenv")).FieldValue == "1")
                    {
                        fileOutput += "\nenable=1\n\n";
                    }
                    else
                    {
                        fileOutput += "\nenable=0\n\n";
                    }
                    IPAddress ip = IPAddress.Parse(_gameProfile.ConfigValues.Find(x => x.FieldName.Equals("NetworkAdapterIP")).FieldValue);
                    fileOutput += "[keychip]\nsubnet=" + GameRunningCode.Utilities.GameRunningUtils.GetNetworkAddress(ip, IPAddress.Parse("255.255.255.0")) +
                                  "\n\n[gpio]\ndipsw1=";
                    if (_gameProfile.ConfigValues.Find(x => x.FieldName.Equals("EnableDistServ")).FieldValue == "true" || _gameProfile.ConfigValues.Find(x => x.FieldName.Equals("EnableDistServ")).FieldValue == "1")
                    {
                        fileOutput += "1\n\n";
                    }
                    else
                    {
                        fileOutput += "0\n\n";
                    }

                    fileOutput += "[io3]\nmode=";

                    fileOutput += "tp\n";
                    int shift = 0;
                    if (_gameProfile.ConfigValues.Find(x => x.FieldName.Equals("EnableRealShifter")).FieldValue == "true" || _gameProfile.ConfigValues.Find(x => x.FieldName.Equals("EnableRealShifter")).FieldValue == "1")
                    {
                        shift = 1;
                    }
                    fileOutput += "pos_shifter=" + shift + "\nautoNeutral=1\nsingleStickSteering=1\nrestrict=" + _gameProfile.ConfigValues.Find(x => x.FieldName.Equals("WheelRestriction")).FieldValue + "\n\n[dinput]\ndeviceName=\nshifterName=\nbrakeAxis=RZ\naccelAxis=Y\nstart=3\nviewChg=10\nshiftDn=1\nshiftUp=2\ngear1=1\ngear2=2\ngear3=3\ngear4=4\ngear5=5\ngear6=6\nreverseAccelAxis=0\nreverseBrakeAxis=0\n";

                    if (File.Exists(Path.GetDirectoryName(_gameProfile.GamePath) + "\\segatools.ini"))
                    {
                        File.Delete(Path.GetDirectoryName(_gameProfile.GamePath) + "\\segatools.ini");
                    }
                    File.WriteAllText((Path.GetDirectoryName(_gameProfile.GamePath) + "\\segatools.ini"), fileOutput);
                    //RunAndWait(Path.GetDirectoryName(_gameProfile.GamePath) + "\\inject.exe",$" -d -k {loaderDll}.dll " + gameDir + "\\amdaemon.exe -c configDHCP_Final_Common.json configDHCP_Final_JP.json configDHCP_Final_JP_ST1.json configDHCP_Final_JP_ST2.json configDHCP_Final_EX.json configDHCP_Final_EX_ST1.json configDHCP_Final_EX_ST2.json");

                    ThreadStart ths = null;
                    Thread th = null;
                    ths = new ThreadStart(() => GameRunningCode.EmulatorHelpers.SegaToolsHelper.BootMinime());
                    th = new Thread(ths);
                    th.Start();

                    ThreadStart ths2 = null;
                    Thread th2 = null;
                    ths2 = new ThreadStart(() => GameRunningCode.EmulatorHelpers.SegaToolsHelper.BootAmdaemon(Path.GetDirectoryName(_gameProfile.GamePath)));
                    th2 = new Thread(ths2);
                    th2.Start();

                    ThreadStart ths3 = null;
                    Thread th3 = null;
                    ths3 = new ThreadStart(() => GameRunningCode.EmulatorHelpers.SegaToolsHelper.BootServerbox(Path.GetDirectoryName(_gameProfile.GamePath)));
                    th3 = new Thread(ths3);
                    th3.Start();

                }

                if (Lazydata.ParrotData.SilentMode && _gameProfile.EmulatorType != EmulatorType.Lindbergh &&
                    _gameProfile.EmulatorType != EmulatorType.N2 &&
                    _gameProfile.EmulatorType != EmulatorType.ElfLdr2 &&
                    _gameProfile.EmulatorType != EmulatorType.LinuxLoader)
                {
                    info.WindowStyle = ProcessWindowStyle.Hidden;
                    info.RedirectStandardError = true;
                    info.RedirectStandardOutput = true;
                    info.CreateNoWindow = true;
                }
                else if (Lazydata.ParrotData.SilentMode &&
                         (_gameProfile.EmulatorType == EmulatorType.ElfLdr2 ||
                          _gameProfile.EmulatorType == EmulatorType.Lindbergh ||
                          _gameProfile.EmulatorType == EmulatorType.LinuxLoader))
                {
                    info.WindowStyle = ProcessWindowStyle.Hidden;
                    info.CreateNoWindow = true;
                }
                else
                {
                    info.WindowStyle = ProcessWindowStyle.Normal;
                }

                if (InputCode.ButtonMode == EmulationProfile.NamcoMkdx)
                {
                    // make sure the game isn't already running still
                    try
                    {
                        Regex regex = new Regex(@"MK_AGP3_FINAL.*");

                        foreach (Process p in Process.GetProcesses("."))
                        {
                            if (regex.Match(p.ProcessName).Success)
                            {
                                p.Kill();
                            }
                        }
                    }
                    catch (Exception)
                    {
                        Debug.WriteLine("Attempted to kill a game process that wasn't running (this is fine)");
                    }
                }

                if (InputCode.ButtonMode == EmulationProfile.EXVS2)
                {
                    // make sure the game isn't already running still
                    try
                    {
                        Regex regex = new Regex(@"AMAuthd.*");

                        foreach (Process p in Process.GetProcesses("."))
                        {
                            if (regex.Match(p.ProcessName).Success)
                            {
                                p.Kill();
                                Console.WriteLine("killed amauth!");
                            }
                        }

                        regex = new Regex(@"exvs2_exe_Release.*");

                        foreach (Process p in Process.GetProcesses("."))
                        {
                            if (regex.Match(p.ProcessName).Success)
                            {
                                p.Kill();
                            }
                        }
                    }
                    catch (Exception)
                    {
                        Debug.WriteLine("Attempted to kill a game process that wasn't running (this is fine)");
                    }
                }

                if (InputCode.ButtonMode == EmulationProfile.EXVS2XB)
                {
                    // make sure the game isn't already running still
                    try
                    {
                        Regex regex = new Regex(@"AMAuthd.*");

                        foreach (Process p in Process.GetProcesses("."))
                        {
                            if (regex.Match(p.ProcessName).Success)
                            {
                                p.Kill();
                                Console.WriteLine("killed amauth!");
                            }
                        }

                        regex = new Regex(@"vsac25_Release.*");

                        foreach (Process p in Process.GetProcesses("."))
                        {
                            if (regex.Match(p.ProcessName).Success)
                            {
                                p.Kill();
                            }
                        }
                    }
                    catch (Exception)
                    {
                        Debug.WriteLine("Attempted to kill a game process that wasn't running (this is fine)");
                    }
                }

                if (_gameProfile.GameNameInternal.StartsWith("Tekken 7"))
                {
                    FieldInformation tk7lang = new FieldInformation();
                    foreach (var t in _gameProfile.ConfigValues)
                    {
                        if (t.FieldName == "Language")
                        {
                            tk7lang = t;
                        }
                    }

                    string lang = "us";
                    if (tk7lang.FieldValue == "us" || tk7lang.FieldValue == "jp" || tk7lang.FieldValue == "kr" ||
                        tk7lang.FieldValue == "as" || tk7lang.FieldValue == "cn")
                    {
                        lang = tk7lang.FieldValue;
                    }
                    File.WriteAllText(Path.GetDirectoryName(_gameLocation) + "../../../Content/Config/tekken.ini",
                        "Ver=\"1.06\"\r\nLanguage=\"" + lang + "\"\r\nRegion=\"" + lang + "\"\r\nLoadVsyncOff=\"off\"\r\nNonWaitStageLoad=\"off\"\r\nINITIALIZE_SEQUENCE_ERR_CHECK=\"off\"\r\nauthtype=\"OFFLINE\"\r\n");
                }

                if (InputCode.ButtonMode == EmulationProfile.GaiaAttack4)
                {
                    short _widthGA4 = 1280;
                    short _heightGA4 = 720;
                    short.TryParse(width.FieldValue, out _widthGA4);
                    short.TryParse(height.FieldValue, out _heightGA4);
                    string _region = region.FieldValue;
                    File.WriteAllText(Path.Combine(Path.GetDirectoryName(_gameLocation), "MINIGUN.INI"), "REGION\t\t" + _region + "\r\n" + "CNFNAME\t\t.\\OpenParrot\\GA4\r\nRANKFILE\t.\\OpenParrot\\\r\nPRJENABLE   \t1\r\nSCREEN_WIDTH\t" + _widthGA4 + "\r\n" + "SCREEN_HEIGHT\t" + _heightGA4 + "\r\nRENDER_WIDTH\t" + _widthGA4 + "\r\n" + "RENDER_HEIGHT\t" + _heightGA4 + "\r\nRENDER_WIDTH3D\t" + _widthGA4 + "\r\n" + "RENDER_HEIGHT3D\t" + _heightGA4 + "\r\n");
                }

                if (InputCode.ButtonMode == EmulationProfile.HauntedMuseum)
                {
                    short _widthHM = 1280;
                    short _heightHM = 720;
                    short.TryParse(width.FieldValue, out _widthHM);
                    short.TryParse(height.FieldValue, out _heightHM);
                    string _region = region.FieldValue;
                    File.WriteAllText(Path.Combine(Path.GetDirectoryName(_gameLocation), "MUSEUM.INI"), "REGION\t\t" + _region + "\r\n" + "CNFNAME\t\t.\\OpenParrot\\HM\r\nRANKFILE\t.\\OpenParrot\\\r\nPRJENABLE   \t1\r\nSCREEN_WIDTH\t" + _widthHM + "\r\n" + "SCREEN_HEIGHT\t" + _heightHM + "\r\nRENDER_WIDTH\t" + _widthHM + "\r\n" + "RENDER_HEIGHT\t" + _heightHM + "\r\nRENDER_WIDTH3D\t" + _widthHM + "\r\n" + "RENDER_HEIGHT3D\t" + _heightHM + "\r\n");
                }

                if (InputCode.ButtonMode == EmulationProfile.HauntedMuseum2)
                {
                    short _widthHM2 = 1280;
                    short _heightHM2 = 720;
                    short.TryParse(width.FieldValue, out _widthHM2);
                    short.TryParse(height.FieldValue, out _heightHM2);
                    string _region = region.FieldValue;
                    File.WriteAllText(Path.Combine(Path.GetDirectoryName(_gameLocation), "HAUNTED2.INI"), "REGION\t\t" + _region + "\r\n" + "CNFNAME\t\t.\\OpenParrot\\HM2\r\nRANKFILE\t.\\OpenParrot\\\r\nPRJENABLE   \t1\r\nSCREEN_WIDTH\t" + _widthHM2 + "\r\n" + "SCREEN_HEIGHT\t" + _heightHM2 + "\r\nRENDER_WIDTH\t" + _widthHM2 + "\r\n" + "RENDER_HEIGHT\t" + _heightHM2 + "\r\nRENDER_WIDTH3D\t" + _widthHM2 + "\r\n" + "RENDER_HEIGHT3D\t" + _heightHM2 + "\r\n");
                }

                if (InputCode.ButtonMode == EmulationProfile.SegaInitialD)
                {
                    var newCard = _gameProfile.ConfigValues.FirstOrDefault(x => x.FieldName == "EnableNewCardCode");
                    if (newCard == null || newCard.FieldValue == "0")
                    {
                        RunAndWait(loaderExe,
                            $"{loaderDll} \"{Path.Combine(Path.GetDirectoryName(_gameLocation), "picodaemon.exe")}");
                    }
                }

                if (InputCode.ButtonMode == EmulationProfile.ALLSSWDC)
                {
                    // boot tdrserver.exe if its the main cab
                    var isSwdcMainCab = _gameProfile.ConfigValues.FirstOrDefault(x => x.FieldName == "Main Cabinet");
                    var isOfflineMode = _gameProfile.ConfigValues.FirstOrDefault(x => x.FieldName == "Offline Mode");

                    if (isOfflineMode != null && isOfflineMode.FieldValue != "0")
                    {
                        if (isSwdcMainCab != null && isSwdcMainCab.FieldValue != "0")
                        {
                            string tdrserverPath = Path.Combine(Path.GetDirectoryName(_gameLocation), @"..\..\..\..\..\Tools", "tdrserver.exe");
                            if (File.Exists(tdrserverPath))
                            {
                                RunAndWait(loaderExe, $"{loaderDll} \"{tdrserverPath}\"");
                            }
                        }
                    }
                }

                if (_gameProfile.EmulationProfile == EmulationProfile.SegaInitialDLindbergh || _gameProfile.EmulationProfile == EmulationProfile.SegaInitialD
                    || _gameProfile.EmulationProfile == EmulationProfile.Rambo
                    || _gameProfile.EmulationProfile == EmulationProfile.Vf5Lindbergh || _gameProfile.EmulationProfile == EmulationProfile.Vf5cLindbergh)
                {
                    GameRunningCode.Utilities.GameRunningUtils.CheckAMDDriver();
                }

                if (ShouldRunGenericSecondExecutable() && _secondExeFirst)
                    RunAndWait(loaderExe, $"{loaderDll} \"{_gameLocation2}\" {_secondExeArguments}");

                // minimize if requested
                info.WindowStyle = _gameRunning._launchMinimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal;

                Debug.WriteLine("Main App minimized: " + _gameRunning._launchMinimized);
                // intel openssl workaround
                if (_gameProfile.EmulationProfile == EmulationProfile.ALLSSWDC ||
                _gameProfile.EmulationProfile == EmulationProfile.IDZ ||
                _gameProfile.EmulationProfile == EmulationProfile.ALLSSCHRONO ||
                _gameProfile.EmulationProfile == EmulationProfile.NxL2 ||
                _gameProfile.EmulationProfile == EmulationProfile.RawThrillsFNF ||
                _gameProfile.EmulationProfile == EmulationProfile.ALLSHOTDSD ||
                _gameProfile.EmulationProfile == EmulationProfile.ALLSFGO ||
                _gameProfile.EmulationProfile == EmulationProfile.TimeCrisis5 ||
                _gameProfile.EmulationProfile == EmulationProfile.JojoLastSurvivor ||
                _gameProfile.EmulationProfile == EmulationProfile.DenshaDeGo ||
                _gameProfile.EmulationProfile == EmulationProfile.ALLSIDTA ||
                _gameProfile.EmulationProfile == EmulationProfile.SegaOlympic2020
                )
                {
                    try
                    {
                        info.UseShellExecute = false;
                        info.EnvironmentVariables.Add("OPENSSL_ia32cap", ":~0x20000000");
                        //Trace.WriteLine("openssl fix applied");
                    }
                    catch
                    {
                        //Trace.WriteLine("woops, openssl fix already applied by user");
                    }

                }

                var cmdProcess = new Process
                {
                    StartInfo = info
                };

                cmdProcess.OutputDataReceived += (sender, e) =>
                {
                    // Prepend line numbers to each line of the output.
                    if (string.IsNullOrEmpty(e.Data)) return;
                    try
                    {
                        textBoxConsole.Dispatcher.Invoke(() => textBoxConsole.AppendText("\n" + e.Data),
                        DispatcherPriority.Background);
                    }
                    catch
                    {
                        // swallow exception so exiting from something like launchbox doesnt cause an error message
                        Console.WriteLine("Ignoring textBoxConsoleDispatcher exception.");
                    }

                    Console.WriteLine(e.Data);
                };

                cmdProcess.EnableRaisingEvents = true;

                cmdProcess.Start();
                if (Lazydata.ParrotData.SilentMode &&
                    _gameProfile.EmulatorType != EmulatorType.Lindbergh &&
                    _gameProfile.EmulatorType != EmulatorType.N2 &&
                    _gameProfile.EmulatorType != EmulatorType.ElfLdr2)
                {
                    cmdProcess.BeginOutputReadLine();
                }
                Console.WriteLine(info.FileName);
                Console.WriteLine(info.Arguments);

                if (ShouldRunGenericSecondExecutable() && !_secondExeFirst)
                    RunAndWait(loaderExe, $"{loaderDll} \"{_gameLocation2}\" {_secondExeArguments}");

                //cmdProcess.WaitForExit();
                bool idzRun = false;
#if DEBUG
                if (_gameRunning.jvsDebug != null)
                {
                    _gameRunning.jvsDebug.StartDebugInputThread();
                }
#endif
                while (!cmdProcess.HasExited)
                {
                    if (IsForceQuitRequested())
                    {
                        TryKillProcess(cmdProcess);
                    }

                    if (_gameProfile.EmulationProfile == EmulationProfile.SegaToolsIDZ)
                    {
                        Application.Current.Dispatcher.Invoke((Action)delegate
                        {
                            if (System.Windows.Input.Keyboard.IsKeyDown(Key.Escape))
                            {
                                GameRunningCode.EmulatorHelpers.SegaToolsHelper.KillIDZ();

                                FreeConsole();
                                idzRun = true;
                            }
                        });

                    }

                    Thread.Sleep(500);
                }

                // cxbxr re-launches itself - monitor the child process until it's truly gone
                if (_gameProfile.EmulatorType == EmulatorType.cxbxr)
                {
                    int notFoundCount = 0;
                    while (notFoundCount < 3)
                    {
                        Thread.Sleep(500);
                        bool found = false;
                        try
                        {
                            foreach (var p in Process.GetProcessesByName("cxbxr-ldr"))
                            {
                                found = true;
                                p.Dispose();
                                break;
                            }
                        }
                        catch
                        {
                            // ignore access errors
                        }

                        if (found)
                        {
                            notFoundCount = 0;

                            if (IsForceQuitRequested())
                            {
                                try
                                {
                                    foreach (var p in Process.GetProcessesByName("cxbxr-ldr"))
                                    {
                                        p.Kill();
                                        p.Dispose();
                                    }
                                }
                                catch { }
                                break;
                            }
                        }
                        else
                        {
                            notFoundCount++;
                        }
                    }
                }

                StopMiceToolsSidecarProcesses(miceSidecarProcesses);

#if DEBUG
                if (_gameRunning.jvsDebug != null)
                {
                    _gameRunning.jvsDebug.CloseThread = true;
                }
#endif

                Analytics.DisableSending();
                var forceQuitRequested = IsForceQuitRequested();

                if (!forceQuitRequested && _gameProfile.EmulatorType != EmulatorType.cxbxr)
                    GameErrorMessage.ShowGameError(cmdProcess.ExitCode);

                _gameRunning.TerminateThreads();

                if (!idzRun && _gameProfile.EmulationProfile == EmulationProfile.SegaToolsIDZ)
                {
                    //just in case it's been stopped some other way
                    GameRunningCode.EmulatorHelpers.SegaToolsHelper.KillIDZ();
                    FreeConsole();
                }
                if (runEmuOnly || cmdLaunch)
                {
                    Application.Current.Dispatcher.Invoke(Application.Current.Shutdown);
                }
                else
                {
                    CompleteGameRun(textBoxConsole, forceQuitRequested && !_exitHotkeyQuitRequested);
                }
            });
            gameThread.Start();
        }
        private void ConfigureDolphinIni(bool isTatsuvscap)
        {
            string configPath = Path.Combine(".", "CrediarDolphin", "User", "Config", "Dolphin.ini");

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(configPath));

                var lines = new List<string>();
                bool coreSection = false;
                bool foundCore = false;

                var coreSettings = new Dictionary<string, string>
        {
            {"SIDevice0", "11"},
            {"SIDevice1", "6"},
            {"SIDevice2", "0"},
            {"SIDevice3", "0"},
            {"SerialPort1", isTatsuvscap ? "255" : "6"},
            {"SlotA", "14"},
            {"SlotB", "14"},
            {"MEM1Size", "0x04000000"},
            {"MEM2Size", "0x08000000"},
            {"RAMOverrideEnable", isTatsuvscap ? "True" : "False"}
        };

                var processedSettings = new HashSet<string>();
                bool foundAnalytics = false;
                bool inAnalyticsSection = false;
                bool analyticsEnabledSet = false;
                bool permissionAskedSet = false;

                if (File.Exists(configPath))
                {
                    var existingLines = File.ReadAllLines(configPath);

                    for (int i = 0; i < existingLines.Length; i++)
                    {
                        string line = existingLines[i];
                        string trimmedLine = line.Trim();

                        if (trimmedLine == "[Core]")
                        {
                            coreSection = true;
                            foundCore = true;
                            lines.Add(line);
                            continue;
                        }

                        if (trimmedLine.StartsWith("[") && trimmedLine.EndsWith("]"))
                        {
                            if (coreSection)
                            {
                                foreach (var setting in coreSettings)
                                {
                                    if (!processedSettings.Contains(setting.Key))
                                        lines.Add($"{setting.Key} = {setting.Value}");
                                }
                            }

                            coreSection = false;

                            inAnalyticsSection = trimmedLine == "[Analytics]";
                            if (inAnalyticsSection)
                                foundAnalytics = true;

                            lines.Add(line);
                            continue;
                        }

                        if (coreSection && trimmedLine.Contains("="))
                        {
                            string key = trimmedLine.Split('=')[0].Trim();
                            if (coreSettings.ContainsKey(key))
                            {
                                lines.Add($"{key} = {coreSettings[key]}");
                                processedSettings.Add(key);
                                continue;
                            }
                        }

                        if (inAnalyticsSection)
                        {
                            if (trimmedLine.StartsWith("ID"))
                                continue; // Skip the ID line

                            if (trimmedLine.StartsWith("Enabled"))
                            {
                                lines.Add("Enabled = False");
                                analyticsEnabledSet = true;
                                continue;
                            }

                            if (trimmedLine.StartsWith("PermissionAsked"))
                            {
                                lines.Add("PermissionAsked = True");
                                permissionAskedSet = true;
                                continue;
                            }
                        }

                        lines.Add(line);
                    }

                    if (coreSection)
                    {
                        foreach (var setting in coreSettings)
                        {
                            if (!processedSettings.Contains(setting.Key))
                                lines.Add($"{setting.Key} = {setting.Value}");
                        }
                    }
                }

                if (!foundCore)
                {
                    lines.Add("[Core]");
                    foreach (var setting in coreSettings)
                        lines.Add($"{setting.Key} = {setting.Value}");
                }

                if (!foundAnalytics)
                {
                    lines.Add("");
                    lines.Add("[Analytics]");
                    lines.Add("Enabled = False");
                    lines.Add("PermissionAsked = True");
                }
                else
                {
                    // Add missing keys to existing [Analytics] section
                    int insertIndex = lines.FindIndex(l => l.Trim() == "[Analytics]") + 1;

                    if (!analyticsEnabledSet)
                        lines.Insert(insertIndex++, "Enabled = False");

                    if (!permissionAskedSet)
                        lines.Insert(insertIndex, "PermissionAsked = True");
                }

                File.WriteAllLines(configPath, lines);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error updating Dolphin config: {ex.Message}");
            }
        }

        private void CreateOrUpdatePlayConfig(string configPath, Dictionary<string, (string type, string value)> configValues)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(configPath));

            var xmlDoc = new System.Xml.XmlDocument();

            if (File.Exists(configPath))
            {
                xmlDoc.Load(configPath);
            }
            else
            {
                xmlDoc.LoadXml("<Config></Config>");
            }

            var rootNode = xmlDoc.DocumentElement;

            foreach (var config in configValues)
            {
                var existingNode = xmlDoc.SelectSingleNode($"//Preference[@Name='{config.Key}']");

                if (existingNode != null)
                {
                    existingNode.Attributes["Value"].Value = config.Value.value;
                }
                else
                {
                    var newNode = xmlDoc.CreateElement("Preference");
                    newNode.SetAttribute("Name", config.Key);
                    newNode.SetAttribute("Type", config.Value.type);
                    newNode.SetAttribute("Value", config.Value.value);
                    rootNode.AppendChild(newNode);
                }
            }

            xmlDoc.Save(configPath);
        }

        private void CreateOrUpdatePcsx2x6Config(string configPath, Dictionary<string, string> configValues)
        {
            if (!File.Exists(configPath))
            {
                Debug.WriteLine($"PCSX2.ini not found at {configPath}, skipping config update");
                return;
            }

            var lines = File.ReadAllLines(configPath).ToList();
            string currentSection = null;
            var updated = new HashSet<string>();
            var sectionIndices = new Dictionary<string, int>();
            int bigPictureLine = -1;

            for (int i = 0; i < lines.Count; i++)
            {
                string trimmed = lines[i].Trim();

                if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
                {
                    currentSection = trimmed.Substring(1, trimmed.Length - 2);
                    sectionIndices[currentSection] = i;
                    continue;
                }

                if (currentSection == null) continue;

                int eq = trimmed.IndexOf('=');
                if (eq < 0) continue;

                string key = trimmed.Substring(0, eq).Trim();
                if (key == "StartBigPictureMode")
                {
                    bigPictureLine = i; // remove and re-insert at end of [UI]
                }
                else if (configValues.ContainsKey(key))
                {
                    lines[i] = $"{key} = {configValues[key]}";
                    updated.Add(key);
                }
            }

            // Remove existing StartBigPictureMode so we can re-insert at end of [UI]
            if (bigPictureLine >= 0)
            {
                lines.RemoveAt(bigPictureLine);
                // Rebuild section indices after removal
                sectionIndices.Clear();
                string sec = null;
                for (int i = 0; i < lines.Count; i++)
                {
                    string t = lines[i].Trim();
                    if (t.StartsWith("[") && t.EndsWith("]"))
                    {
                        sec = t.Substring(1, t.Length - 2);
                        sectionIndices[sec] = i;
                    }
                }
            }

            // Find the last line index of a section (index of next section header, or end of list)
            int FindSectionEnd(int headerIdx)
            {
                for (int i = headerIdx + 1; i < lines.Count; i++)
                {
                    string t = lines[i].Trim();
                    if (t.StartsWith("[") && t.EndsWith("]"))
                        return i;
                }
                return lines.Count;
            }

            // Always insert StartBigPictureMode = true at the very end of [UI]
            if (sectionIndices.TryGetValue("UI", out int uiIdx))
            {
                lines.Insert(FindSectionEnd(uiIdx), "StartBigPictureMode = false");
            }
            else
            {
                lines.Add("[UI]");
                lines.Add("StartBigPictureMode = false");
            }
            updated.Add("StartBigPictureMode");

            File.WriteAllLines(configPath, lines);
            Debug.WriteLine($"PCSX2.ini updated: {string.Join(", ", updated.Select(k => k == "StartBigPictureMode" ? "StartBigPictureMode=false" : $"{k}={configValues[k]}"))}");
        }

        private string GetGraphicsBackendValue()
        {
            if (_gameProfile.ConfigValues.Any(x => x.FieldName == "Graphics Backend" && x.FieldValue == "Vulkan"))
                return "1";

            return "0";
        }

        private string GetGraphicsBackendValuepcsx2x6()
        {
            var backend = _gameProfile.ConfigValues.FirstOrDefault(x => x.FieldName == "Graphics Backend")?.FieldValue;
            switch (backend)
            {
                case "Direct3D 11 (Legacy)": return "3";
                case "OpenGL":               return "12";
                case "Software Renderer":    return "13";
                case "Vulkan":               return "14";
                case "Direct3D 12":          return "15";
                default:                     return "-1"; // Automatic
            }
        }

        private string GetResolutionFactorValuepcsx2x6()
        {
            var resolutionConfig = _gameProfile.ConfigValues.FirstOrDefault(x => x.FieldName == "Resolution");
            switch (resolutionConfig?.FieldValue)
            {
                case "Native":  return "1";
                case "720p":    return "2";
                case "1080p":   return "3";
                case "1440p":   return "4";
                case "1800p":   return "5";
                case "2160p":   return "6";
                case "2520p":   return "7";
                case "2880p":   return "8";
                case "3240p":   return "9";
                case "3600p":   return "10";
                case "3960p":   return "11";
                case "4320p":   return "12";
                default:        return "1";
            }
        }

        private string GetResolutionFactorValue()
        {
            var resolutionConfig = _gameProfile.ConfigValues.FirstOrDefault(x => x.FieldName == "Resolution");

            if (resolutionConfig?.FieldValue == "960p") return "2";
            if (resolutionConfig?.FieldValue == "1920p") return "4";
            if (resolutionConfig?.FieldValue == "4320p") return "8";
            if (resolutionConfig?.FieldValue == "7680p") return "16";

            return "1";
        }

        private void ConfigureRPCS3(bool windowed)
        {
            string configPath = Path.Combine(".", "RPCS3", "Config", "config.yml");

            try
            {
                if (!File.Exists(configPath))
                {
                    Debug.WriteLine("RPCS3 config.yml not found, skipping configuration");
                    return;
                }

                var deserializer = new YamlDotNet.Serialization.DeserializerBuilder()
                    .IgnoreUnmatchedProperties()
                    .Build();

                var serializer = new YamlDotNet.Serialization.SerializerBuilder()
                    .WithIndentedSequences()
                    .Build();

                var yamlContent = File.ReadAllText(configPath);
                var config = deserializer.Deserialize<Dictionary<string, object>>(yamlContent);

                ApplyManualRPCS3Settings(config, windowed);

                // Values taken from GameProfile XML, per game stuff basically
                ApplyProfileRPCS3Settings(config);

                // Fix hdd serial related errors
                ApplyHddFixRPCS3Settings();

                var updatedYaml = serializer.Serialize(config);
                File.WriteAllText(configPath, updatedYaml);

                Debug.WriteLine("RPCS3 config updated successfully");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error updating RPCS3 config: {ex.Message}");
            }
        }

        private void ApplyHddFixRPCS3Settings()
        {
            string hddFixPath = "";
            switch (_gameProfile.ProfileName)
            {
                case "taikogreen":
                case "ttt2u":
                case "DarkEscape4D":
                case "dbzenkai":
                case "AKB48":
                    hddFixPath = Path.Combine(Path.GetDirectoryName(_gameProfile.GamePath), "s357security.bin");
                    break;
                case "DSPS":
                case "RazingStorm":
                    hddFixPath = Path.Combine(Path.GetDirectoryName(_gameProfile.GamePath), "s357secr.bin");
                    break;
                default:
                    hddFixPath = Path.Combine(Path.GetDirectoryName(_gameProfile.GamePath), "s357security.bin");
                    break;
            }
            if (File.Exists(hddFixPath))
            {
                File.Delete(hddFixPath);
                string bla = "";
                File.WriteAllText(hddFixPath, bla);
            }
        }

        private void ApplyManualRPCS3Settings(Dictionary<string, object> config, bool windowed)
        {
            if (!config.ContainsKey("Video"))
                config["Video"] = new Dictionary<object, object>();

            var videoSection = (Dictionary<object, object>)config["Video"];

            videoSection["Fullscreen"] = !windowed;
            videoSection["Frame limit"] = GetRPCS3FrameLimit();
            videoSection["Renderer"] = GetRPCS3Renderer();
            videoSection["Resolution Scale"] = GetRPCS3ResolutionScale();

            var useVsync = _gameProfile.ConfigValues.Any(x => x.FieldName == "Enable VSync" && x.FieldValue == "1");
            videoSection["VSync"] = useVsync;

            if (!config.ContainsKey("Miscellaneous"))
                config["Miscellaneous"] = new Dictionary<object, object>();

            var miscSection = (Dictionary<object, object>)config["Miscellaneous"];
            miscSection["Show mouse and keyboard toggle hint"] = false;
            miscSection["Show capture hints"] = false;

            if (!config.ContainsKey("Core"))
                config["Core"] = new Dictionary<object, object>();

            var coreSection = (Dictionary<object, object>)config["Core"];
            // Apparently might help with stability?
            coreSection["Enable TSX"] = "Disabled";

            ConfigureRPCS3GuiSettings();
        }

        private void ConfigureRPCS3GuiSettings()
        {
            string guiConfigPath = Path.Combine(".", "RPCS3", "GuiConfigs", "CurrentSettings.ini");
            var hideCursor = _gameProfile.ConfigValues.Any(x => x.FieldName == "Hide Cursor" && x.FieldValue == "1");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(guiConfigPath));
                var iniFile = new IniFile(guiConfigPath);
                // Disable double clicking for fullscreen/windowed mode toggle, kinda interferes with lightguns
                iniFile.Write("disableMouse", "true", "GSFrame");

                iniFile.Write("hideMouseGlobal", hideCursor ? "true" : "false", "GSFrame");
                iniFile.Write("lockMouseInFullscreen", "false", "GSFrame");

                Debug.WriteLine("RPCS3 GUI config updated");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error updating RPCS3 GUI config: {ex.Message}");
            }
        }

        private void ApplyProfileRPCS3Settings(Dictionary<string, object> config)
        {
            var rpcs3Config = GetRPCS3ConfigFromGameProfile();

            if (rpcs3Config == null || !rpcs3Config.Any())
                return;

            foreach (var section in rpcs3Config)
            {
                try
                {
                    string sectionName = section.Key;

                    if (!config.ContainsKey(sectionName))
                        config[sectionName] = new Dictionary<object, object>();

                    var yamlSection = (Dictionary<object, object>)config[sectionName];

                    foreach (var setting in section.Value)
                    {
                        object value = ConvertRPCS3Value(setting.Value);
                        yamlSection[setting.Key] = value;

                        Debug.WriteLine($"RPCS3 config: Set {sectionName}.{setting.Key} = {value}");
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error applying RPCS3 section {section.Key}: {ex.Message}");
                }
            }
        }

        private Dictionary<string, Dictionary<string, string>> GetRPCS3ConfigFromGameProfile()
        {
            var result = new Dictionary<string, Dictionary<string, string>>();

            if (_gameProfile?.RPCS3Config?.ConfigItems == null || !_gameProfile.RPCS3Config.ConfigItems.Any())
                return result;

            var groupedItems = _gameProfile.RPCS3Config.ConfigItems
                .Where(item => !string.IsNullOrEmpty(item.Category) && !string.IsNullOrEmpty(item.Name) && !string.IsNullOrEmpty(item.Value))
                .GroupBy(item => item.Category);

            foreach (var categoryGroup in groupedItems)
            {
                var categorySettings = new Dictionary<string, string>();

                foreach (var configItem in categoryGroup)
                {
                    categorySettings[configItem.Name] = configItem.Value;
                }

                if (categorySettings.Any())
                {
                    result[categoryGroup.Key] = categorySettings;
                }
            }

            return result;
        }

        private object ConvertRPCS3Value(string value)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            if (value.ToLower() == "true") return true;
            if (value.ToLower() == "false") return false;

            if (int.TryParse(value, out int intValue)) return intValue;
            if (double.TryParse(value, out double doubleValue)) return doubleValue;

            return value;
        }

        private string GetRPCS3FrameLimit()
        {
            string frameLimit;

            switch (_gameProfile.ProfileName)
            {
                case "AKB48":
                    frameLimit = "30";
                    break;
                default: // for most games
                    frameLimit = "Auto";
                    break;
            }

            // Check if there's a custom frame limit in config values
            var customFrameLimit = _gameProfile.ConfigValues?.FirstOrDefault(x => x.FieldName == "Frame Limit");
            if (customFrameLimit != null && !string.IsNullOrEmpty(customFrameLimit.FieldValue))
            {
                frameLimit = customFrameLimit.FieldValue;
            }

            return frameLimit;
        }

        private string GetRPCS3Renderer()
        {
            // Use the same logic as Play emulator - check for Graphics Backend config value
            if (_gameProfile.ConfigValues.Any(x => x.FieldName == "Graphics Backend" && x.FieldValue == "Vulkan"))
            {
                return "Vulkan";
            }

            // Default to OpenGL if not explicitly set to Vulkan
            return "OpenGL";
        }

        private string GetRPCS3ResolutionScale()
        {
            string resolutionScale = "100";
            // Use the same logic as Play emulator - check for Graphics Backend config value
            var customResScale = _gameProfile.ConfigValues?.FirstOrDefault(x => x.FieldName == "Resolution Scale");
            if (customResScale != null && !string.IsNullOrEmpty(customResScale.FieldValue))
            {
                resolutionScale = customResScale.FieldValue;
            }

            return resolutionScale;
        }

        private void ConfigureCxbxr()
        {
            try
            {
                string cxbxrDir = Path.Combine(Directory.GetCurrentDirectory(), "cxbxr");

                // Ensure required directories exist
                string emuMediaBoardDir = Path.Combine(cxbxrDir, "TeknoParrot", "EmuMediaBoard");
                string chihiroDir = Path.Combine(emuMediaBoardDir, "Chihiro");

                Directory.CreateDirectory(emuMediaBoardDir);
                Directory.CreateDirectory(chihiroDir);

                // Create empty settings.ini if it doesn't exist
                string settingsPath = Path.Combine(cxbxrDir, "TeknoParrot", "settings.ini");
                if (!File.Exists(settingsPath))
                {
                    File.Create(settingsPath).Dispose();
                }

                // Check for required Chihiro EEPROM files
                string[] chihiroFiles =
                {
                    "ic10_g24lc64.bin",
                    "pc20_g24lc64.bin",
                    "ic11_24lc024.bin"
                };

                // Check for required EmuMediaBoard flash file
                string[] mediaBoardFiles =
                {
                    "fpr21042_m29w160et.bin"
                };

                var missingFiles = new List<string>();
                foreach (var file in chihiroFiles)
                {
                    if (!File.Exists(Path.Combine(chihiroDir, file)))
                    {
                        missingFiles.Add(Path.Combine(chihiroDir, file));
                    }
                }
                foreach (var file in mediaBoardFiles)
                {
                    if (!File.Exists(Path.Combine(emuMediaBoardDir, file)))
                    {
                        missingFiles.Add(Path.Combine(emuMediaBoardDir, file));
                    }
                }

                if (missingFiles.Count > 0)
                {
                    string missingList = string.Join("\n", missingFiles);
                    MessageBoxHelper.WarningOK(
                        $"The following bios files are missing:\n\n{missingList}\n\nPlease acquire these files yourself and place them in the correct directories.");
                        return;
                }

                // Patch region byte in ic10_g24lc64.bin at offset 0x1F00
                var regionConfig = _gameProfile.ConfigValues.FirstOrDefault(x => x.FieldName == "Region");
                if (regionConfig != null)
                {
                    byte regionByte = 0x01; // default to Japan
                    switch (regionConfig.FieldValue)
                    {
                        case "JAPAN":
                            regionByte = 0x01;
                            break;
                        case "USA":
                            regionByte = 0x02;
                            break;
                        case "EXPORT":
                            regionByte = 0x03;
                            break;
                    }

                    string biosPath = Path.Combine(chihiroDir, "ic10_g24lc64.bin");
                    if (File.Exists(biosPath))
                    {
                        using (var fs = new FileStream(biosPath, FileMode.Open, FileAccess.Write))
                        {
                            fs.Seek(0x1F00, SeekOrigin.Begin);
                            fs.WriteByte(regionByte);
                        }
                    }
                }

                Debug.WriteLine("cxbxr directories configured successfully");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error configuring cxbxr: {ex.Message}");
            }
        }
    }
}
