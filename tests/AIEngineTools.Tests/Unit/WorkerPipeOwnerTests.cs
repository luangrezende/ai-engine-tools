using System.Security.Principal;
using AIEngineTools.Infrastructure;

namespace AIEngineTools.Tests.Unit;

public sealed class WorkerPipeOwnerTests
{
    private static readonly SecurityIdentifier User = new("S-1-5-21-1-2-3-1001");
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier Other = new("S-1-5-21-1-2-3-1002");

    [Fact]
    public void Elevated_client_accepts_pipe_owned_by_its_user_sid()
    {
        Assert.True(WorkerPipe.IsTrustedOwner(User, User, Administrators));
    }

    [Fact]
    public void Client_accepts_pipe_owned_by_its_token_default_owner()
    {
        Assert.True(WorkerPipe.IsTrustedOwner(Administrators, User, Administrators));
    }

    [Fact]
    public void Client_refuses_pipe_owned_by_another_user_or_without_owner()
    {
        Assert.False(WorkerPipe.IsTrustedOwner(Other, User, Administrators));
        Assert.False(WorkerPipe.IsTrustedOwner(null, User, User));
    }
}
