using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace MP7ExtendedMag.Client
{
    [BepInPlugin("com.20fpsguy.mp7extendedmag", "MP7ExtendedMag.Client", "2.0.0")]
    public class Plugin : BasePlugin
    {
        private const string Mag60 = "bb16a44aa61800ad2a1186fd";
        internal static ConfigEntry<float> ReloadSpeed;

        public override void Load()
        {
            ReloadSpeed = Config.Bind(
                "Reload",
                "Mag60ReloadSpeed",
                0.75f,
                new ConfigDescription(
                    "Reload and mag-check animation speed with the 60-round magazine. 1 is the stock speed.",
                    new AcceptableValueRange<float>(0.3f, 1f)));
            new StartPatch().Enable();
            new ResetPatch().Enable();
            new CheckPatch().Enable();
        }

        internal static bool IsDrum(Magazine mag) => mag != null && mag.StringTemplateId == Mag60;
    }

    internal class StartPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(Player.FirearmController.ReloadExternalMagOperation), "Start",
                new[] { typeof(Player.FirearmController.ReloadExternalMagResult), typeof(Callback) });

        [PatchPostfix]
        private static void Postfix(
            Player.FirearmController.ReloadExternalMagOperation __instance,
            Player.FirearmController.ReloadExternalMagResult reloadExternalMagResult)
        {
            var c = __instance.Controller;
            var buff = c?._buffInfo;
            if (buff == null) return;
            var factor = Plugin.IsDrum(reloadExternalMagResult?.NextMagazine) ? Plugin.ReloadSpeed.Value : 1f;
            c.FirearmsAnimator.SetSpeedParameters(buff.ReloadSpeed * factor, buff.SwapSpeed);
        }
    }

    internal class ResetPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(Player.FirearmController.ReloadExternalMagOperation), "Reset");

        [PatchPostfix]
        private static void Postfix(Player.FirearmController.ReloadExternalMagOperation __instance)
        {
            var c = __instance.Controller;
            var buff = c?._buffInfo;
            if (buff == null) return;
            c.FirearmsAnimator.SetSpeedParameters(buff.ReloadSpeed, buff.SwapSpeed);
        }
    }

    // Stays slowed until the next reload resets it; only matters while the 60 is in the gun.
    internal class CheckPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(Player.FirearmController), "CheckAmmo");

        [PatchPrefix]
        private static void Prefix(Player.FirearmController __instance)
        {
            var buff = __instance._buffInfo;
            if (buff == null || !Plugin.IsDrum(__instance.Item?.GetCurrentMagazine())) return;
            __instance.FirearmsAnimator.SetSpeedParameters(
                buff.ReloadSpeed * Plugin.ReloadSpeed.Value, buff.SwapSpeed);
        }
    }
}
