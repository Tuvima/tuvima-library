using MediaEngine.Api.Tests.WorldQualification;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};
return await WorldOperator.ExecuteAsync(args, stop.Token);
