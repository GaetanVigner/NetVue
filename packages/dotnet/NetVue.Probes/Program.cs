using NetVue.Probes;

// Two probes, one project. Both answer questions BenchmarkDotNet structurally
// cannot: LoadProbe measures a latency DISTRIBUTION under concurrency where BDN
// reports a mean for one caller at a time, and HostProbe measures a per-PROCESS
// property (time to ready, working set) that BDN's in-process iteration model
// cannot isolate.
//
// Not run by CI on every push -- they take minutes and their absolute numbers
// move with whatever else the machine is doing. Run them deliberately, and
// compare within one sitting rather than across days.

if (args.Length == 0)
{
    Console.Error.WriteLine("""
        Usage:
          dotnet run -- load [kestrel|kestrel-remap|inproc] [requests]
              Throughput and p50/p90/p99/p99.9 across concurrency levels 1..128.
              "kestrel"       the shipped dispatch (cached table)
              "kestrel-remap" IAppModule.RemapApiPerRequest = true, the pre-cache behaviour
              "inproc"        no HTTP at all -- the floor a direct transport would approach

          dotnet run -- host [full|full-nolog|slim] [requests]
              Time to ready, per-request cost and working set per host flavour.
              "full"       WebApplication.CreateBuilder plus default logging providers
              "full-nolog" the same, providers cleared
              "slim"       CreateSlimBuilder, providers cleared -- what NetVue.Host ships
        """);
    return 1;
}

var probe = args[0];
var rest = args.Skip(1).ToArray();

switch (probe)
{
    case "load":
        await LoadProbe.RunAsync(rest);
        return 0;

    case "host":
        await HostProbe.RunAsync(rest);
        return 0;

    default:
        Console.Error.WriteLine($"Unknown probe '{probe}'. Expected 'load' or 'host'.");
        return 1;
}
