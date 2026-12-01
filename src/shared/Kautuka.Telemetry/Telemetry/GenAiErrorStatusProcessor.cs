using System.Diagnostics;

using OpenTelemetry;

namespace Kautuka.Telemetry.Telemetry;

internal sealed class GenAiErrorStatusProcessor : BaseProcessor<Activity>
{
    public override void OnEnd(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (activity.Status == ActivityStatusCode.Error
            && activity.StatusDescription is not null
            && activity.Source.Name is "Experimental.Microsoft.Extensions.AI" or "Experimental.Microsoft.Agents.AI")
        {
            // The frameworks put exception text here even when sensitive-data capture is off.
            activity.SetStatus(ActivityStatusCode.Error);
        }
    }
}
