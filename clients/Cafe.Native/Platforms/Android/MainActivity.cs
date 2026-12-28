using Android.App;
using Android.Content.PM;
namespace Cafe.Native;
[Activity(Label="Cafe ERP", MainLauncher=true, ConfigurationChanges=ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public sealed class MainActivity : MauiAppCompatActivity { }
