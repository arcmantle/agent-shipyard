using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Storage.ControlDatabase;

/// <summary>The control database refused an operation. The message is safe to show to the caller.</summary>
public sealed class ControlStoreException(string message) : RpcDomainException(message);
