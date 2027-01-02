using System;
using System.Collections.Generic;

namespace KompasDrawingTools;

// KOMPAS UndoContainer groups user commands, it does not undo a failed call.
// Capture all selected objects before executing any of the writes.
internal sealed class DrawingChanges
{
    private readonly List<(string Name, Action Write, Action Restore)> blocks = new();

    internal void Add(string name, Action write, Action restore) => blocks.Add((name, write, restore));

    internal void Apply(DrawingResult result, Action? verify = null, Action? beforeWrite = null)
    {
        for (int index = 0; index < blocks.Count; index++)
        {
            bool checking = false;
            bool started = false;
            try
            {
                beforeWrite?.Invoke();
                started = true;
                blocks[index].Write();
                if (index + 1 == blocks.Count && verify != null)
                {
                    checking = true;
                    verify();
                }
            }
            catch (Exception error)
            {
                result.Record(checking ? "Итоговая проверка" : blocks[index].Name, error);
                result.DemandFrame = null;
                result.Notes.Clear();
                // An API call can fail after changing the current object.
                // One failed restoration must not prevent all the others.
                for (int i = started ? index : index - 1; i >= 0; i--)
                {
                    var block = blocks[i];
                    try
                    {
                        block.Restore();
                        result.Restored.Add(block.Name);
                    }
                    catch (Exception recovery)
                    {
                        result.RecoveryUncertain = true;
                        result.Record("Не подтверждено восстановление — " + block.Name, recovery);
                    }
                }
                return;
            }
        }
        foreach (var block in blocks) result.Completed.Add(block.Name);
    }
}

internal sealed class DrawingResult
{
    internal DemandFrame? DemandFrame { get; set; }
    internal List<string> Completed { get; } = new();
    internal List<string> Restored { get; } = new();
    internal List<string> Errors { get; } = new();
    internal List<string> Notes { get; } = new();
    internal bool UndoGrouped { get; set; }
    internal bool RecoveryUncertain { get; set; }

    internal List<string> Diagnostics { get; } = new();

    internal void Record(string stage, Exception error)
    {
        Errors.Add(stage + " — " + error.Message);
        Diagnostics.Add(DrawingDiagnostics.Failure(stage, error));
    }

    // A cleanup failure is supplementary. Preserve the primary result.
    internal void Cleanup(string label, Action close)
    {
        try { close(); }
        catch (Exception error) { Record(label, error); }
    }
}
