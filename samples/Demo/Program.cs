using System;
using System.IO;
using HOH.SoftwareUpdate.Core.Runtime;

internal static class Program
{
    private static void Main(string[] args)
    {
        var root = AppDomain.CurrentDomain.BaseDirectory;
        if (UpdateStartup.HandOff(Path.Combine(root, "SoftwareUpdate", "terminal.json"))) return;
        var message = File.ReadAllText(Path.Combine(root, "message.txt"));
        Console.WriteLine(message);
        File.AppendAllText(Path.Combine(root, "demo.log"), message.Trim() + "|" + string.Join("|", args) + Environment.NewLine);
    }
}
