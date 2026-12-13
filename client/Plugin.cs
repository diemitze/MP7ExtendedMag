using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using EFT;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace MP7ExtendedMag.Client
{
    [BepInPlugin("20fpsguy.mp7extendedmag.client", "MP7ExtendedMag.Client", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal const string Mag60 = "bb16a44aa61800ad2a1186fd";
        internal static ConfigEntry<float> ReloadSpeed;

        private void Awake()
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
    }

    internal class StartPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            typeof(Player.FirearmController.ReloadExternalMagOperation)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .First(m => m.Name == "Start"
                    && m.GetParameters().Length == 2
                    && m.GetParameters()[0].ParameterType == typeof(Player.FirearmController.ReloadExternalMagResult));

        [PatchPostfix]
        private static void Postfix(
            Player.FirearmController.ReloadExternalMagOperation __instance,
            Player.FirearmController.ReloadExternalMagResult reloadExternalMagResult)
        {
            var mag = reloadExternalMagResult?.NextMagazine;
            var c = __instance.Controller;
            var buff = c._buffInfo;
            var factor = mag != null && mag.TemplateId == Plugin.Mag60 ? Plugin.ReloadSpeed.Value : 1f;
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
            if (c?._buffInfo == null) return;
            c.FirearmsAnimator.SetSpeedParameters(c._buffInfo.ReloadSpeed, c._buffInfo.SwapSpeed);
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
            var c = __instance;
            var mag = c?.Item?.GetCurrentMagazine();
            if (mag == null || mag.TemplateId != Plugin.Mag60 || c._buffInfo == null) return;
            c.FirearmsAnimator.SetSpeedParameters(
                c._buffInfo.ReloadSpeed * Plugin.ReloadSpeed.Value, c._buffInfo.SwapSpeed);
        }
    }
}
