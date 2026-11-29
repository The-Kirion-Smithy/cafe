using Microsoft.Maui.Controls.Hosting;
using Microsoft.Maui.Hosting;
namespace Cafe.Native;
public static class MauiProgram
{
    public static MauiApp CreateMauiApp() => MauiApp.CreateBuilder().UseMauiApp<CafeApp>().Build();
}
