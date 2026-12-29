using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using PizzaChat.Agent;

namespace PizzaChat.Samples;

/// <summary>
/// A graph workflow without any model: large orders pause for a manager's approval. Checkpoints are written
/// to disk, and the run is resumed by reading them back, as after a restart.
/// </summary>
internal static class WorkflowSample
{
    private const decimal ApprovalLimit = 50;

    internal sealed record KitchenOrder(string Items, decimal Total, bool Approved);

    public static async Task RunAsync(AgentOptions settings)
    {
        var folder = Directory.CreateTempSubdirectory("pizza-workflow-");

        try
        {
            await RunUntilDoneAsync(new KitchenOrder("1 large cheese pizza", 16, Approved: true), folder);
            await RunUntilDoneAsync(new KitchenOrder("10 large veg pizzas", 170, Approved: false), folder);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static Workflow Build()
    {
        var intake = ((Func<KitchenOrder, KitchenOrder>)(order => order)).BindAsExecutor("Intake");
        var manager = RequestPort.Create<KitchenOrder, KitchenOrder>("ManagerApproval").BindAsExecutor();
        var kitchen = ((Func<KitchenOrder, string>)(order => order.Approved
            ? $"Baking: {order.Items}"
            : $"Cancelled: {order.Items}")).BindAsExecutor("Kitchen");

        return new WorkflowBuilder(intake)
            .AddEdge<KitchenOrder>(intake, manager, order => order!.Total >= ApprovalLimit)
            .AddEdge<KitchenOrder>(intake, kitchen, order => order!.Total < ApprovalLimit)
            .AddEdge(manager, kitchen)
            .WithOutputFrom(kitchen)
            .Build();
    }

    private static async Task RunUntilDoneAsync(KitchenOrder order, DirectoryInfo folder)
    {
        Console.WriteLine($"Order: {order.Items} (${order.Total})");
        CheckpointInfo? saved = null;
        var waiting = false;

        using (var store = new FileSystemJsonCheckpointStore(folder))
        {
            await using var run = await InProcessExecution.RunStreamingAsync(
                Build(), order, CheckpointManager.CreateJson(store));

            await foreach (var workflowEvent in run.WatchStreamAsync(blockOnPendingRequest: false))
            {
                switch (workflowEvent)
                {
                    case SuperStepCompletedEvent { CompletionInfo.Checkpoint: { } checkpoint }:
                        saved = checkpoint;
                        break;
                    case RequestInfoEvent:
                        waiting = true;
                        break;
                    case WorkflowOutputEvent output:
                        Console.WriteLine($"  {output.Data}");
                        break;
                }
            }
        }

        if (!waiting || saved is null)
        {
            return;
        }

        Console.WriteLine("  Waiting for the manager. The run is stopped; only the checkpoint on disk remains.");

        using var reopened = new FileSystemJsonCheckpointStore(folder);
        await using var resumed = await InProcessExecution.ResumeStreamingAsync(
            Build(), saved, CheckpointManager.CreateJson(reopened));

        // Watching keeps going after the answer is sent, until the workflow has nothing left to do.
        await foreach (var workflowEvent in resumed.WatchStreamAsync())
        {
            if (workflowEvent is RequestInfoEvent info && info.Request.TryGetDataAs<KitchenOrder>(out var pending))
            {
                Console.WriteLine("  Resumed. The manager approves.");
                await resumed.SendResponseAsync(info.Request.CreateResponse(pending with { Approved = true }));
            }
            else if (workflowEvent is WorkflowOutputEvent output)
            {
                Console.WriteLine($"  {output.Data}");
            }
        }
    }
}
