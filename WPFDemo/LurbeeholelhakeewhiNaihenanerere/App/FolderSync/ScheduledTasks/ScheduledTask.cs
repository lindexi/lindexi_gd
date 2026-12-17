using System.Globalization;
using System.Security.Principal;
using System.Xml;
using System.Xml.Linq;

namespace FolderSync.ScheduledTasks;

internal enum Frequency { Daily, Weekly, Interval, Logon }

internal sealed record ScheduledTask(Frequency Frequency, TimeOnly Time, DayOfWeek Day, TimeSpan Interval)
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    internal XElement Build(string executable, string file, string description)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!.Value;
        var now = DateTime.Now;
        var start = now.Date.Add(Time.ToTimeSpan());
        if (Frequency == Frequency.Interval) start = now.Add(Interval);
        else if (start <= now) start = start.AddDays(1);
        if (Frequency == Frequency.Weekly) start = start.AddDays(((int)Day - (int)start.DayOfWeek + 7) % 7);
        var boundary = new XElement(Ns + "StartBoundary", start.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture));
        var trigger = Frequency switch
        {
            Frequency.Logon => new XElement(Ns + "LogonTrigger", new XElement(Ns + "UserId", user)),
            Frequency.Interval => new XElement(Ns + "TimeTrigger",
                new XElement(Ns + "Repetition", new XElement(Ns + "Interval", XmlConvert.ToString(Interval))), boundary),
            Frequency.Weekly => new XElement(Ns + "CalendarTrigger", boundary,
                new XElement(Ns + "ScheduleByWeek", new XElement(Ns + "WeeksInterval", 1),
                    new XElement(Ns + "DaysOfWeek", new XElement(Ns + Day.ToString())))),
            _ => new XElement(Ns + "CalendarTrigger", boundary,
                new XElement(Ns + "ScheduleByDay", new XElement(Ns + "DaysInterval", 1)))
        };
        return new XElement(Ns + "Task", new XAttribute("version", "1.2"),
            new XElement(Ns + "RegistrationInfo", new XElement(Ns + "Description", description)),
            new XElement(Ns + "Triggers", trigger),
            new XElement(Ns + "Principals", new XElement(Ns + "Principal", new XAttribute("id", "Author"),
                new XElement(Ns + "UserId", user), new XElement(Ns + "LogonType", "InteractiveToken"),
                new XElement(Ns + "RunLevel", "LeastPrivilege"))),
            new XElement(Ns + "Settings",
                new XElement(Ns + "MultipleInstancesPolicy", "Parallel"),
                new XElement(Ns + "DisallowStartIfOnBatteries", false),
                new XElement(Ns + "StopIfGoingOnBatteries", false),
                new XElement(Ns + "ExecutionTimeLimit", "PT0S")),
            new XElement(Ns + "Actions", new XAttribute("Context", "Author"), new XElement(Ns + "Exec",
                new XElement(Ns + "Command", executable),
                new XElement(Ns + "Arguments", $"--auto-sync true --task-file \"{file}\""))));
    }

    internal static void Register(string name, XElement definition)
    {
        const int create = 2, interactiveToken = 3;
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        dynamic folder = service.GetFolder(@"\");
        folder.RegisterTask(name, definition.ToString(), create, null, null, interactiveToken, null);
    }
}
