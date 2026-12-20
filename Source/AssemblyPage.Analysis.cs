using System;
using System.Collections.Generic;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    private readonly Queue<string> history=new();
    private string coverage="Состав не прочитан.";
    private bool awaitingComposition;

    private void RecordOperation(string stage, TimeSpan elapsed, Exception? error)
    {
        string result=error switch
        {
            null=>"завершено",
            OperationCanceledException=>"отменено",
            _=>$"{error.GetType().Name} · 0x{error.HResult:X8} · {AssemblyAnalysis.Clean(error.Message)}"
        };
        if (history.Count>=12) history.Dequeue();
        history.Enqueue($"{DateTime.Now:HH:mm:ss} · {stage.TrimEnd('…')} · {elapsed.TotalSeconds:0.0} с · {result}");
        if (error!=null) coverage="Последняя операция не завершена. Ниже показаны доступные данные предыдущих этапов.";
    }

    internal AssemblyAnalysis Analyze() => new(composition,history,errors,warnings,
        review,results,OptionsFor,coverage,preview.Worker,sizeErrors,awaitingComposition);

    private void ShowAnalysisReport()
    {
        using var dialog=new IssueDialog(SupportPage.Technology,analysis:Analyze,showAnalysis:true);
        dialog.ShowDialog(this);
    }
}
