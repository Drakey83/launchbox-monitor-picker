// Compile-time stand-ins for the parts of LaunchBox's plugin API this project uses. Names,
// namespaces and signatures match Unbroken.LaunchBox.Plugins.dll 14.1 exactly (checked by
// StubCompatibilityTests against a real install). At runtime LaunchBox's own assembly is used.
#pragma warning disable CA1716 // Names must match LaunchBox's API.

namespace Unbroken.LaunchBox.Plugins.Data
{
    public interface IGame
    {
        string Id { get; }

        string Title { get; set; }

        string Platform { get; set; }

        string ApplicationPath { get; set; }
    }

    public interface IAdditionalApplication
    {
        string Name { get; set; }

        string ApplicationPath { get; set; }
    }

    public interface IEmulator
    {
        string Title { get; set; }

        string ApplicationPath { get; set; }
    }
}

namespace Unbroken.LaunchBox.Plugins
{
    using Unbroken.LaunchBox.Plugins.Data;

    public interface IGameLaunchingPlugin
    {
        void OnBeforeGameLaunching(IGame game, IAdditionalApplication app, IEmulator emulator);

        void OnAfterGameLaunched(IGame game, IAdditionalApplication app, IEmulator emulator);

        void OnGameExited();
    }

    public interface ISystemEventsPlugin
    {
        void OnEventRaised(string eventType);
    }
}
