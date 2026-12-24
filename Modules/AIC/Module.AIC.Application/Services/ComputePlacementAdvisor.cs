using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SGS.Modules.AIC.Application.Options;
using SGS.Modules.AIC.Application.Strategies;
using SGS.Modules.AIC.Application.Tidal;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AIC.Application.Services;

/// <summary>依目前負載與分流策略回覆閘道：留在地端或溢出到雲端。</summary>
public sealed class ComputePlacementAdvisor(AiTaskScheduler scheduler, SaturationGate gate, TidalSchedule tidal, IServiceProvider strategies,
    IOptionsMonitor<AiComputeOptions> options) : IAiPlacementAdvisor
{
    public AiPlacementAdvice Advise(AiPlacementRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var o = options.CurrentValue.Placement;
        var load = scheduler.GetLoad(request.Tier);
        var saturated = gate.Update(load.Waiting, load.Wait, o);
        return strategies.GetRequiredKeyedService<IComputePlacementStrategy>(o.Strategy)
            .Decide(new PlacementInput(request, saturated, load.LocalAvailable, tidal.OffPeakUntil() is not null));
    }
}
