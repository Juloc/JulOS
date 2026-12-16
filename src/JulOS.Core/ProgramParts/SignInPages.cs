using Base.Web;
using JulOS.Access;

// COMPILED INTO EACH PROGRAM, not into JulOS.Core (the csproj of the library leaves this folder out; the two programs link it).
// The base maps the pages it finds in the program's own assembly, and a program has only its own (docs/SIGNIN-SERVICE.md, step 1). The pages of the sign-in code are abstract classes of JulOS.Core
// that carry the route, the permission and the budget (the attributes are inherited); these are the classes the base finds. They are `internal` so that no program names the other's.
namespace JulOS.Hub;

internal sealed class SignInProblemPage(BaseAppOptions options) : IssuerProblemPage(options);

internal sealed class SignInNoAccessPage(ReadAppName readName, ReadAskState readAsk, RequestAppAccess ask, BaseAppOptions options) : IssuerNoAccessPage(readName, readAsk, ask, options);

internal sealed class SignInSignedOutPage(ReadSignOut read, BaseAppOptions options) : IssuerSignedOutPage(read, options);

internal sealed class SignInEndSessionPage(ReadSignOut read, SignOutThroughApp signOut, BaseAppOptions options) : IssuerEndSessionPage(read, signOut, options);
