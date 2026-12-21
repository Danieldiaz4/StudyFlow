using Android.App;
using Android.Content.PM;
using Android.Content.Res;
using Android.OS;
using StudyFlow.Platforms.Android.Helpers;

namespace StudyFlow
{
    [Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
    public class MainActivity : MauiAppCompatActivity
    {
        // Al salir de la pantalla de inicio Android puede conservar los iconos claros del splash.
        protected override void OnPostResume()
        {
            base.OnPostResume();
            if (Resources?.Configuration is { } configuration)
                SystemBars.Apply(this, configuration);
        }

        // Con ConfigChanges.UiMode la actividad no se recrea al cambiar el tema del sistema: las barras se ajustan aquí.
        public override void OnConfigurationChanged(Configuration newConfig)
        {
            base.OnConfigurationChanged(newConfig);
            SystemBars.Apply(this, newConfig);
        }
    }
}
