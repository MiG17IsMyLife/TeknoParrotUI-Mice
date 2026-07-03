using System.Collections.Generic;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Keys = System.Windows.Forms.Keys;

namespace TeknoParrotUi.Common
{
    public static class GameProfileLoader
    {
        public static List<GameProfile> GameProfiles { get; set; }
        public static List<GameProfile> UserProfiles { get; set; }

        private const string GenericLinuxLoaderKeychipSerial = "AAJE-01A99999999";
        private const string InitialD4ExportKeychipSerial = "AAGX-01A99999999";

        private static readonly Dictionary<string, string[]> ConfigFieldAliases = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "naominet_jp", new[] { "NetworkRedirect" } },
            { "Gateway", new[] { "NetworkRouter" } },
            { "InShopSubnet", new[] { "NetworkSubnet" } }
        };

        private static readonly Dictionary<string, int> PreserveConfigDefaultsUntilRevision = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { "ID4", 5 },
            { "ID4Kai", 5 },
            { "ID4Exp", 5 }
        };

        private static readonly HashSet<string> InitialD4NetworkFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "OfflineMode",
            "SimulateNetwork",
            "Launch ServerBox",
            "naominet_jp",
            "InShopSubnet"
        };

        private static bool ShouldKeepTargetConfigDefault(string profileName, string fieldName, int sourceRevision, int targetRevision)
        {
            if (!PreserveConfigDefaultsUntilRevision.TryGetValue(profileName, out var preserveUntilRevision))
                return false;

            return sourceRevision < preserveUntilRevision &&
                   targetRevision == preserveUntilRevision &&
                   InitialD4NetworkFields.Contains(fieldName);
        }

        private static string GetMigratedConfigValue(GameProfile sourceProfile, string targetFieldName)
        {
            var directValue = sourceProfile.ConfigValues?.FirstOrDefault(x =>
                string.Equals(x.FieldName, targetFieldName, StringComparison.OrdinalIgnoreCase));

            if (directValue != null)
                return directValue.FieldValue;

            if (!ConfigFieldAliases.TryGetValue(targetFieldName, out var aliases))
                return null;

            foreach (var alias in aliases)
            {
                var aliasValue = sourceProfile.ConfigValues?.FirstOrDefault(x =>
                    string.Equals(x.FieldName, alias, StringComparison.OrdinalIgnoreCase));

                if (aliasValue != null)
                    return aliasValue.FieldValue;
            }

            return null;
        }

        private static void NormalizeMigratedConfigDefaults(string profileName, GameProfile gameProfile)
        {
            if (!string.Equals(profileName, "ID4Exp", StringComparison.OrdinalIgnoreCase))
                return;

            var keychip = gameProfile.ConfigValues?.FirstOrDefault(x =>
                string.Equals(x.FieldName, "keychip_serial", StringComparison.OrdinalIgnoreCase));

            if (keychip != null && string.Equals(keychip.FieldValue, GenericLinuxLoaderKeychipSerial, StringComparison.OrdinalIgnoreCase))
                keychip.FieldValue = InitialD4ExportKeychipSerial;
        }

        public static void LoadProfiles(bool onlyUserProfiles)
        {
            var origProfiles = Directory.GetFiles("GameProfiles\\", "*.xml");
            Directory.CreateDirectory("UserProfiles");
            var userProfiles = Directory.GetFiles("UserProfiles\\", "*.xml");

            var profileList = new List<GameProfile>();
            var userprofileList = new List<GameProfile>();

            if (!onlyUserProfiles)
            {
                foreach (var file in origProfiles)
                {
                    var gameProfile = JoystickHelper.DeSerializeGameProfile(file, false);

                    if (gameProfile == null)
                        continue;

                    var profileName = Path.GetFileNameWithoutExtension(file);

                    var isThereOther = userProfiles.FirstOrDefault(x => Path.GetFileName(x) == Path.GetFileName(file));
                    if (!string.IsNullOrWhiteSpace(isThereOther))
                    {
                        var other = JoystickHelper.DeSerializeGameProfile(isThereOther, true);

                        if (other == null)
                            continue;

                        if (other.GameProfileRevision == gameProfile.GameProfileRevision)
                        {
                            other.FileName = isThereOther;
                            other.ProfileName = profileName;
                            other.IconName = "Icons/" + profileName + ".png";
                            other.GameInfo = JoystickHelper.DeSerializeMetadata(file);
                            if (other.GameInfo != null)
                            {
                                other.GameNameInternal = other.GameInfo.game_name;
                                other.GameGenreInternal = other.GameInfo.game_genre;
                                if (other.GameInfo.icon_name != "")
                                {
                                    other.IconName = "Icons/" + other.GameInfo.icon_name;
                                }
                            }
                            else
                            {
                                other.GameNameInternal = Path.GetFileNameWithoutExtension(file) + " (Metadata Missing)";
                            }

                            profileList.Add(other);
                            continue;
                        }
                        else
                        {
                            //woah automapper
                            Debug.WriteLine("gameprofile " + gameProfile.GameProfileRevision + " userprofile " + other.GameProfileRevision);

                            for (int i = 0; i < other.JoystickButtons.Count; i++)
                            {
                                var button = gameProfile.JoystickButtons.FirstOrDefault(x => string.Equals(x.ButtonName, other.JoystickButtons[i].ButtonName, StringComparison.OrdinalIgnoreCase));

                                if (button != null)
                                {
                                    button.DirectInputButton = other.JoystickButtons[i].DirectInputButton;
                                    button.XInputButton = other.JoystickButtons[i].XInputButton;
                                    button.RawInputButton = other.JoystickButtons[i].RawInputButton;
                                    button.BindNameDi = other.JoystickButtons[i].BindNameDi;
                                    button.BindNameXi = other.JoystickButtons[i].BindNameXi;
                                    button.BindNameRi = other.JoystickButtons[i].BindNameRi;
                                    button.BindName = other.JoystickButtons[i].BindName;

                                    // Clear DolphinBar binds without DevicePath
                                    if (button.BindNameRi != null && button.BindNameRi.Contains("DolphinBar") && string.IsNullOrWhiteSpace(button.RawInputButton?.DevicePath))
                                    {
                                        var riButton = new RawInputButton
                                        {
                                            DevicePath = "",
                                            DeviceType = RawDeviceType.None,
                                            MouseButton = RawMouseButton.None,
                                            KeyboardKey = Keys.None
                                        };

                                        button.RawInputButton = riButton;
                                        button.BindNameRi = "";
                                    }
                                }
                            }

                            for (int i = 0; i < gameProfile.ConfigValues.Count; i++)
                            {
                                var fieldName = gameProfile.ConfigValues[i].FieldName;
                                var migratedValue = GetMigratedConfigValue(other, fieldName);
                                if (migratedValue != null && !ShouldKeepTargetConfigDefault(profileName, fieldName, other.GameProfileRevision, gameProfile.GameProfileRevision))
                                    gameProfile.ConfigValues[i].FieldValue = migratedValue;
                            }

                            NormalizeMigratedConfigDefaults(profileName, gameProfile);

                            gameProfile.FileName = isThereOther;
                            gameProfile.ProfileName = profileName;
                            gameProfile.IconName = "Icons/" + profileName + ".png";
                            gameProfile.GameInfo = JoystickHelper.DeSerializeMetadata(file);
                            if (gameProfile.GameInfo != null)
                            {
                                gameProfile.GameNameInternal = gameProfile.GameInfo.game_name;
                                gameProfile.GameGenreInternal = gameProfile.GameInfo.game_genre;
                                if (gameProfile.GameInfo.icon_name != "")
                                {
                                    gameProfile.IconName = "Icons/" + gameProfile.GameInfo.icon_name;
                                }
                            }
                            gameProfile.GamePath = other.GamePath;
                            gameProfile.GamePath2 = other.GamePath2;
                            JoystickHelper.SerializeGameProfile(gameProfile);
                            profileList.Add(gameProfile);
                            continue;
                        }
                    }
                    gameProfile.FileName = file;
                    gameProfile.ProfileName = profileName;
                    gameProfile.IconName = "Icons/" + profileName + ".png";
                    gameProfile.GameInfo = JoystickHelper.DeSerializeMetadata(file);
                    if (gameProfile.GameInfo != null)
                    {
                        if (gameProfile.GameInfo.icon_name != "")
                        {
                            gameProfile.IconName = "Icons/" + gameProfile.GameInfo.icon_name;
                        }
                        gameProfile.GameNameInternal = gameProfile.GameInfo.game_name;
                        gameProfile.GameGenreInternal = gameProfile.GameInfo.game_genre;
                    }
                    else
                    {
                        gameProfile.GameNameInternal = Path.GetFileNameWithoutExtension(file) + " (Metadata Missing)";
                    }

                    profileList.Add(gameProfile);

                    if (!File.Exists(gameProfile.IconName))
                    {
                        Debug.WriteLine($"{gameProfile.FileName} icon is missing! - {gameProfile.IconName}");
                    }
                }

                GameProfiles = profileList.OrderBy(x => x.GameNameInternal).ToList();
            }

            foreach (var file in userProfiles)
            {
                var gameProfile = JoystickHelper.DeSerializeGameProfile(file, false);
                if (gameProfile == null) continue;
                var profileName = Path.GetFileNameWithoutExtension(file);
                var isThereOther = origProfiles.FirstOrDefault(x => Path.GetFileName(x) == Path.GetFileName(file));
                if (!string.IsNullOrWhiteSpace(isThereOther))
                {
                    var other = JoystickHelper.DeSerializeGameProfile(isThereOther, true);
                    if (other == null) continue;

                    if (other.GameProfileRevision == gameProfile.GameProfileRevision)
                    {
                        gameProfile.FileName = file;
                        gameProfile.ProfileName = profileName;
                        gameProfile.IconName = "Icons/" + profileName + ".png";
                        gameProfile.GameInfo = JoystickHelper.DeSerializeMetadata(file);
                        if (gameProfile.GameInfo != null)
                        {
                            if (gameProfile.GameInfo.icon_name != "")
                            {
                                gameProfile.IconName = "Icons/" + gameProfile.GameInfo.icon_name;
                            }
                            gameProfile.GameNameInternal = gameProfile.GameInfo.game_name;
                            gameProfile.GameGenreInternal = gameProfile.GameInfo.game_genre;
                        }
                        else
                        {
                            gameProfile.GameNameInternal = Path.GetFileNameWithoutExtension(file) + " (Metadata Missing)";
                        }
                        userprofileList.Add(gameProfile);
                    }
                    else
                    {
                        other.FileName = isThereOther;
                        other.ProfileName = profileName;
                        other.IconName = "Icons/" + profileName + ".png";
                        other.GameInfo = JoystickHelper.DeSerializeMetadata(file);
                        if (other.GameInfo != null)
                        {
                            if (other.GameInfo.icon_name != "")
                            {
                                other.IconName = "Icons/" + other.GameInfo.icon_name;
                            }
                            other.GameNameInternal = other.GameInfo.game_name;
                            other.GameGenreInternal = other.GameInfo.game_genre;
                        }
                        else
                        {
                            other.GameNameInternal = Path.GetFileNameWithoutExtension(file) + " (Metadata Missing)";
                        }
                        userprofileList.Add(other);
                        continue;
                    }
                }
            }
            UserProfiles = userprofileList.OrderBy(x => x.GameNameInternal).ToList();
        }

        static GameProfileLoader()
        {
            LoadProfiles(false);
        }
    }
}
