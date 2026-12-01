using System.Text.Json;
using MathGraph.OperatorVsExpansion;

if (args.Length > 1 || (args.Length == 1 && args[0] != "--json"))
{
    Console.Error.WriteLine("Usage: MathGraph.OperatorVsExpansion [--json]");
    return 2;
}

var study = Experiment.Run();
if (args.Length == 1)
    Console.WriteLine(JsonSerializer.Serialize(study, new JsonSerializerOptions { WriteIndented = true }));
else
    StudyReport.Write(study, Console.Out);
return 0;
