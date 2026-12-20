using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Protocol;

// Building the command schema uses reflection and runtime generic instantiation unavailable in the Native AOT launcher.
using var writer = new WireWriter();
HubProtocol.WriteHello(writer, "Launcher");
File.WriteAllBytes(args[0], writer.Written);
