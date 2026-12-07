using AppWorkflow.Worker;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "App Workflow Scheduler";
});

builder.Services.Configure<WorkflowSchedulerWorkerOptions>(
    builder.Configuration.GetSection("WorkflowScheduler"));
builder.Services.AddHttpClient<WorkflowRunStartClient>();
builder.Services.AddHostedService<WorkflowSchedulerWorker>();

await builder.Build().RunAsync();
