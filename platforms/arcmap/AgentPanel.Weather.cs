using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class AgentPanel
    {
        private readonly WeatherBanner weatherBanner = new WeatherBanner { Dock = DockStyle.Fill };
        private void InitializeWeather()
        {
            welcomeLayout.Controls.Add(weatherBanner, 0, 0);
            weatherBanner.LayoutChanged += () => PositionWelcome();
            weatherBanner.SelectCity += async () => { try { await PickWeatherCity(this); } catch (System.Exception error) { DisplayError(error); } };
        }
        private Task PickWeatherCity(IWin32Window owner)
        {
            if (busy) return Task.CompletedTask;
            using (var dialog = new CityDialog(preferences["weatherLocation"] as JObject)) {
                if (dialog.ShowDialog(owner) != DialogResult.OK) return Task.CompletedTask;
                var next = (JObject)preferences.DeepClone(); next["weatherLocation"] = dialog.Value.DeepClone();
                AgentSettings.SavePreferences(next); preferences = next; weatherBanner.Configure(next["weatherLocation"] as JObject);
            }
            return Task.CompletedTask;
        }
    }
}
