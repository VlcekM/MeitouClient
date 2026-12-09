using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Meitou.Tests")]
[assembly: InternalsVisibleTo("meitou-viewer")]
[assembly: InternalsVisibleTo("meitou-metal-host")]
[assembly: InternalsVisibleTo("meitou-tools")]
// The UI-free part of the mod contract lives in Meitou.Simulation (docs/modding.md "Assemblies"); mods built when it was in this assembly bind
// through these forwards.
[assembly: TypeForwardedTo(typeof(Meitou.Modding.GraphicsTab))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.IModDataPhase))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.IModDependents))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.IModSaveData))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.ModApi))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.ModDataContext))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.ModMaps))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.ModNavigation))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.ModSetting))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.ModSettingKind))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.ModSettingsGroup))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.ModTerrain))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.PlacementAsk))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.PlacementRule))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.SettingAttribute))]
[assembly: TypeForwardedTo(typeof(Meitou.Modding.SettingsTabAttribute))]
