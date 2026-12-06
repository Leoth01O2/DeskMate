using System.IO;
using System.Windows.Threading;
using DeskMate.App.Host;
using DeskMate.App.Infrastructure;
using DeskMate.App.Views;
using DeskMate.Core.Models;
using DeskMate.Platform.Windows.Services;

namespace DeskMate.Platform.Tests;

public sealed class CharacterEditorSmokeTests
{
    [Fact]
    public void SettingsAndCharacterEditor_InstantiateCleanly_ForNewAndExistingPacks()
    {
        Exception? threadEx = null;
        Thread sta = new(() =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "DeskMateSmokeTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                using AppLogger logger = new(Path.Combine(tempDir, "logs"));
                using PetRuntimeHost host = new(logger, tempDir);

                SettingsWindow settings = new(host);
                settings.Measure(new System.Windows.Size(820, 610));
                settings.Arrange(new System.Windows.Rect(0, 0, 820, 610));
                settings.UpdateLayout();
                settings.Close();

                CharacterEditorWindow createEditor = new(host, sourcePack: null);
                createEditor.Measure(new System.Windows.Size(960, 700));
                createEditor.Arrange(new System.Windows.Rect(0, 0, 960, 700));
                createEditor.UpdateLayout();
                Assert.True(createEditor.WalkSlotsHost.Children.Count > 0);
                Assert.True(createEditor.RestSlotsHost.Children.Count == 3);
                createEditor.Close();

                CharacterPackDescriptor shadow = host.Characters.First(c => c.Manifest.Id == "shadow-stickman");
                CharacterEditorWindow editEditor = new(host, sourcePack: shadow);
                editEditor.Measure(new System.Windows.Size(960, 700));
                editEditor.Arrange(new System.Windows.Rect(0, 0, 960, 700));
                editEditor.UpdateLayout();
                Assert.Equal(3, editEditor.SpecialSlotsHost.Children.Count);
                Assert.InRange(editEditor.AnchorYSlider.Value, 0.70, 1.00);
                editEditor.AnchorYSlider.Value = 0.82;
                editEditor.UpdateAnchorFloorLineVisual();
                Assert.True(editEditor.PreviewFloorLine.Margin.Top < 145);
                editEditor.Close();

                CharacterPackDescriptor rimuru = host.Characters.First(c => c.Manifest.Id == "rimuru-slime");
                CharacterEditorWindow rimuruEditor = new(host, sourcePack: rimuru);
                rimuruEditor.Measure(new System.Windows.Size(960, 700));
                rimuruEditor.Arrange(new System.Windows.Rect(0, 0, 960, 700));
                rimuruEditor.UpdateLayout();
                Assert.Equal(3, rimuruEditor.SpecialSlotsHost.Children.Count);
                rimuruEditor.Close();

                Assert.StartsWith("DeskMate v", DeskMate.App.Localization.Localizer.Get(AppLanguage.Vi, "FooterNote"), StringComparison.Ordinal);

                QuickReminderDialog quickDlg = new(AppLanguage.Vi);
                quickDlg.Measure(new System.Windows.Size(410, 320));
                quickDlg.Arrange(new System.Windows.Rect(0, 0, 410, 320));
                quickDlg.UpdateLayout();
                quickDlg.Close();

                using WindowsAudioMeter audioMeter = new();
                double peak = audioMeter.ReadPeakLevel();
                Assert.InRange(peak, 0.0, 1.0);

                // Multi-Pet Squad smoke verification: spawn up to 3, render Settings squad chips, remove cleanly back to 1.
                Assert.True(host.AddSquadPet("shadow-stickman"));
                Assert.True(host.AddSquadPet("byte-bot"));
                Assert.Equal(3, host.GetSquadMembers().Count);

                SettingsWindow squadSettings = new(host);
                squadSettings.Measure(new System.Windows.Size(820, 610));
                squadSettings.Arrange(new System.Windows.Rect(0, 0, 820, 610));
                squadSettings.UpdateLayout();
                Assert.Equal(3, squadSettings.SquadChipsPanel.Children.Count);
                squadSettings.Close();

                Assert.True(host.RemoveSquadPet(1));
                Assert.Equal(2, host.GetSquadMembers().Count);
                host.ClearExtraSquadPets();
                Assert.Single(host.GetSquadMembers());

                // Liquid Glass Context Menu + Theme smoke test across Light/Dark palettes & layout build
                using DeskMate.App.UI.LiquidGlassContextMenu glassMenu = new(host, () => { }, () => { }, () => { });
                System.Windows.Size measuredMenu = glassMenu.BuildForLayoutVerification();
                Assert.True(measuredMenu.Width >= 280);
                Assert.True(measuredMenu.Height >= 280);

                DeskMate.App.UI.LiquidGlassTheme.ApplyPalette(glassMenu.Resources, dark: true, hasLiveNativeBackdrop: true);
                glassMenu.RefreshTheme();
                DeskMate.App.UI.LiquidGlassTheme.ApplyPalette(glassMenu.Resources, dark: false, hasLiveNativeBackdrop: false);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        });

        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        Assert.Null(threadEx);
    }
}
