using Hangfire;

namespace Masuit.MyBlogs.Core.Extensions.Hangfire;

public sealed class HangfireActivator(IServiceScopeFactory scopeFactory) : JobActivator
{
    public override JobActivatorScope BeginScope(JobActivatorContext context)
    {
        var scope = scopeFactory.CreateScope();
        return new ServiceScopeActivatorScope(scope);
    }

    private sealed class ServiceScopeActivatorScope(IServiceScope scope) : JobActivatorScope
    {
        public override object Resolve(Type jobType)
        {
            return scope.ServiceProvider.GetService(jobType);
        }

        public override void DisposeScope()
        {
            scope.Dispose();
        }
    }
}
