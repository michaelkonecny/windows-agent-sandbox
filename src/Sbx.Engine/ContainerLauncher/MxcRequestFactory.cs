using Microsoft.Mxc.Sdk.V1;

namespace Sbx.Engine;

/// <summary>Container spec → MXC <see cref="ContainerRequest"/> (spec, Container request).</summary>
internal static class MxcRequestFactory
{
    public static ContainerRequest Build(ContainerSpec spec)
    {
        var listing = new ProcessContainerFilesystemPolicy();
        listing.EnumeratePaths.AddRange(spec.Enumerate);
        var request = new ContainerRequest(spec.CommandLine)
        {
            Filesystem = new FilesystemPolicy(),
            Containment = new Containment.ProcessContainer { Filesystem = listing },
            Ui = new UiPolicy { Disable = false },   // console programs fail with 0xC0000142 without UI
            Network = Network(spec.Network),
            WorkingDirectory = spec.WorkingDirectory,
            InheritDefaultEnvironment = false,
            Environment = new Dictionary<string, string>(spec.Environment),
            TimeoutMs = null,
        };
        request.Filesystem.ReadonlyPaths.AddRange(spec.ReadOnly);
        request.Filesystem.ReadwritePaths.AddRange(spec.ReadWrite);
        request.Filesystem.DeniedPaths.AddRange(spec.Denied);
        return request;
    }

    static NetworkPolicy Network(NetworkSpec network)
    {
        var n = new NetworkPolicy { Egress = new NetworkEgressPolicy(), Ingress = new NetworkIngressPolicy() };
        switch (network)
        {
            case NetworkSpec.None:
                n.Egress.Default = NetworkAction.Deny;
                break;
            case NetworkSpec.ViaProxy p:
                n.Egress.Default = NetworkAction.Deny;
                n.RuntimeConfig = new NetworkRuntimeConfig { NetworkProxy = $"http://127.0.0.1:{p.Port}" };
                n.Ingress.Default = NetworkAction.Allow;        // SDK requirement for an identity-less proxy
                n.Ingress.HostLoopback = NetworkAction.Allow;
                break;
            case NetworkSpec.All:
                n.Egress.Default = NetworkAction.Allow;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(network));
        }
        return n;
    }
}
