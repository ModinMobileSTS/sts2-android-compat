using System;
using System.IO;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Achievements;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Timeline;
using MegaCrit.Sts2.Core.Timeline.Epochs;
using STS2Mobile.Android;

namespace STS2Mobile.Patches;

public static class ExternalSettingsPatches
{
    private static bool _didCheckPendingCommands;

    public static void Apply(Harmony harmony)
    {
        // NGame.GameStartup is async; a normal Harmony postfix runs when the Task is
        // created, before the startup body has loaded Progress.  Consume Android
        // companion commands immediately after progress is initialized instead.
        PatchHelper.Patch(harmony, typeof(SaveManager), "InitProgressData", postfix: PatchHelper.Method(typeof(ExternalSettingsPatches), nameof(InitProgressDataPostfix)));
        PatchHelper.Patch(harmony, typeof(NGame), "Quit", prefix: PatchHelper.Method(typeof(ExternalSettingsPatches), nameof(QuitPrefix)));

        var settingsScreenType = typeof(NGame).Assembly.GetType("MegaCrit.Sts2.Core.Nodes.Screens.Settings.NSettingsScreen");
        if (settingsScreenType != null)
        {
            PatchHelper.Patch(harmony, settingsScreenType, "_Ready", postfix: PatchHelper.Method(typeof(ExternalSettingsPatches), nameof(SettingsScreenReadyPostfix)));
            PatchHelper.Patch(harmony, settingsScreenType, "LocalizeLabels", postfix: PatchHelper.Method(typeof(ExternalSettingsPatches), nameof(SettingsScreenLocalizeLabelsPostfix)));
        }
    }

    public static void InitProgressDataPostfix()
    {
        ApplyPendingUnlockAllIfRequested();
    }

    public static bool QuitPrefix(NGame __instance)
    {
        try
        {
            SaveManager.Instance.SaveSettings();
            SaveManager.Instance.SavePrefsFile();
            SaveManager.Instance.SaveProgressFile();
            SaveManager.Instance.SaveProfile();
            if (CallStaticGodotAppBool("restartToSettingsFromGame"))
            {
                PatchHelper.Log("NGame.Quit redirected to Java settings-shell restart.");
                return false;
            }
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"QuitPrefix failed; falling back to original Quit: {exception}");
        }
        return true;
    }

    public static void SettingsScreenReadyPostfix(Node __instance)
    {
        try
        {
            var content = GetSettingsContent(__instance);
            if (content == null)
                return;
            if (content.GetNodeOrNull("AndroidExternalSettings") != null)
                return;

            var line = new HBoxContainer { Name = "AndroidExternalSettings" };
            line.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            line.AddThemeConstantOverride("separation", 16);

            var label = new Label { Name = "Label", Text = "Android companion settings" };
            label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            label.VerticalAlignment = VerticalAlignment.Center;

            var button = new Button { Name = "Button", Text = "OPEN" };
            button.Pressed += () =>
            {
                if (!OpenCompanionSettings())
                    PatchHelper.Log("Java settings-shell bridge returned false.");
            };

            line.AddChild(label);
            line.AddChild(button);
            content.AddChild(line);
            PatchHelper.Log("Added fallback Android companion settings row.");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"SettingsScreenReadyPostfix failed: {exception.Message}");
        }
    }

    public static void SettingsScreenLocalizeLabelsPostfix(Node __instance)
    {
        try
        {
            var content = GetSettingsContent(__instance);
            var label = content?.GetNodeOrNull<Label>("AndroidExternalSettings/Label");
            if (label != null)
                label.Text = "Android companion settings";
            var button = content?.GetNodeOrNull<Button>("AndroidExternalSettings/Button");
            if (button != null)
                button.Text = "OPEN";
        }
        catch
        {
        }
    }

    public static bool OpenCompanionSettings() => CallStaticGodotAppBool("launchGameSettingsFromGame");

    private static Control GetSettingsContent(Node settingsScreen)
    {
        var generalSettings = settingsScreen.GetNodeOrNull<Node>("%GeneralSettings");
        if (generalSettings == null)
            return null;
        try
        {
            var property = generalSettings.GetType().GetProperty("Content", BindingFlags.Public | BindingFlags.Instance);
            if (property?.GetValue(generalSettings) is Control control)
                return control;
        }
        catch
        {
        }
        return generalSettings.GetNodeOrNull<Control>("Content");
    }

    private static bool CallStaticGodotAppBool(string methodName)
    {
        try
        {
            var javaClassWrapper = Engine.GetSingleton("JavaClassWrapper");
            var wrapper = (GodotObject)javaClassWrapper.Call("wrap", "com.godot.game.GodotApp");
            var result = wrapper.Call(methodName);
            return result.VariantType switch
            {
                Variant.Type.Bool => result.AsBool(),
                Variant.Type.Int => result.AsInt32() != 0,
                _ => false,
            };
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"GodotApp.{methodName} bridge failed: {exception.Message}");
            return false;
        }
    }

    private static void ApplyPendingUnlockAllIfRequested()
    {
        try
        {
            if (_didCheckPendingCommands)
                return;

            var flagPath = AppPaths.PendingUnlockAllPath;
            if (!File.Exists(flagPath))
                return;
            _didCheckPendingCommands = true;
            PatchHelper.Log($"Applying pending unlock-all request from Android companion settings: {flagPath}");
            ApplyUnlockAll();
            File.Delete(flagPath);
            SaveManager.Instance.DeleteCurrentRun();
            SaveManager.Instance.DeleteCurrentMultiplayerRun();
            SaveManager.Instance.SaveProgressFile();
            SaveManager.Instance.SaveProfile();
            PatchHelper.Log("Pending unlock-all request applied.");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Pending unlock-all failed: {exception}");
        }
    }

    private static void ApplyUnlockAll()
    {
        var progress = SaveManager.Instance.Progress;
        progress.EnableFtues = false;
        TrySetLegacyTotalUnlocks(progress);
        progress.CurrentScore = 0;
        progress.PendingCharacterUnlock = ModelId.none;
        progress.MaxMultiplayerAscension = 10;
        progress.PreferredMultiplayerAscension = 10;
#if STS2_TARGET_1130
        progress.MaxBlitzAscension = 5;
        progress.PreferredBlitzAscension = 5;
#endif

        foreach (var character in ModelDb.AllCharacters)
        {
            var stats = progress.GetOrCreateCharacterStats(character.Id);
            stats.MaxAscension = 10;
            stats.PreferredAscension = 10;
        }
        foreach (var card in ModelDb.AllCards)
            progress.MarkCardAsSeen(card.Id);
        foreach (var relic in ModelDb.AllRelics)
            progress.MarkRelicAsSeen(relic.Id);
        foreach (var potion in ModelDb.AllPotions)
            progress.MarkPotionAsSeen(potion.Id);
        foreach (var gameEvent in ModelDb.AllEvents)
            progress.MarkEventAsSeen(gameEvent.Id);
        foreach (var act in ModelDb.Acts)
            progress.MarkActAsSeen(act.Id);

        var ironcladId = ModelDb.GetId<Ironclad>();
        foreach (var monster in ModelDb.Monsters)
        {
            var stats = progress.GetOrCreateEnemyStats(monster.Id);
            if (stats.FightStats.Count == 0)
            {
                stats.FightStats.Add(new FightStats { Character = ironcladId, Wins = 1 });
            }
        }

        // Mode buttons use SaveManager.IsEpochRevealed<T>() directly. Keep the
        // existing epoch records and apply the same canonical override used by
        // the game's unlock-all console command instead of resetting the list.
        foreach (var epochId in EpochModel.AllEpochIds)
            progress.ObtainEpochOverride(epochId, EpochState.Revealed);
#if STS2_TARGET_1130
        // Blitz and Dread also have mode-specific unlock bookkeeping (including
        // their disclaimer FTUE flags). AutoSlayUnlocks is the game's own
        // mode-unlock path; invoke every available mode without depending on
        // the v0.113 two-argument vs v0.114+ three-argument API shape.
        ApplyCanonicalModeUnlocks(progress);
#endif

        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (Achievement achievement in Enum.GetValues<Achievement>())
            progress.AddUnlockedAchievement(achievement, timestamp);
    }

#if STS2_TARGET_1130
    private static void ApplyCanonicalModeUnlocks(ProgressState progress)
    {
        try
        {
            var assembly = typeof(ProgressState).Assembly;
            var unlocksType = assembly.GetType("MegaCrit.Sts2.Core.AutoSlay.AutoSlayUnlocks");
            var modeType = assembly.GetType("MegaCrit.Sts2.Core.AutoSlay.AutoSlayMode");
            if (unlocksType == null || modeType == null || !modeType.IsEnum)
                return;

            MethodInfo apply = null;
            foreach (var candidate in unlocksType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            {
                if (candidate.Name != "Apply")
                    continue;
                var parameters = candidate.GetParameters();
                if (parameters.Length == 2
                    && parameters[0].ParameterType == typeof(ProgressState)
                    && parameters[1].ParameterType == modeType)
                {
                    apply = candidate;
                    break;
                }
                if (parameters.Length == 3
                    && parameters[0].ParameterType == typeof(ProgressState)
                    && parameters[1].ParameterType == modeType
                    && parameters[2].ParameterType == typeof(bool))
                {
                    apply = candidate;
                }
            }

            if (apply == null)
            {
                PatchHelper.Log("Unlock-all: AutoSlayUnlocks.Apply was not found; epoch unlocks remain authoritative.");
                return;
            }

            var hasPopupArgument = apply.GetParameters().Length == 3;
            foreach (var mode in Enum.GetValues(modeType))
            {
                var arguments = hasPopupArgument
                    ? new object[] { progress, mode, false }
                    : new object[] { progress, mode };
                apply.Invoke(null, arguments);
            }
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Unlock-all mode bookkeeping failed: {exception.Message}");
        }
    }
#endif

    private static void TrySetLegacyTotalUnlocks(ProgressState progress)
    {
        try
        {
            var property = typeof(ProgressState).GetProperty("TotalUnlocks", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            var setter = property?.GetSetMethod(nonPublic: true);
            if (setter != null)
                setter.Invoke(progress, new object[] { 18 });
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Unable to set the legacy TotalUnlocks counter; epoch reveal state remains authoritative: {exception.Message}");
        }
    }
}
