using FlashMeasure.Core;
namespace FlashMeasure.App;
public static class IntegrationRunner
{
    public static Task<IntegrationRunResult> RunAsync(MeasurementEngine engine,IntegrationPlan plan,string imagePath)=>IntegrationExecutor.RunAsync(engine,plan,imagePath);
}
