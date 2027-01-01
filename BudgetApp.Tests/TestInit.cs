using System.Runtime.CompilerServices;
using BudgetApp.Infrastructure.Security;

namespace BudgetApp.Tests;

internal static class TestInit
{
    [ModuleInitializer]
    internal static void ConfigureEncryption()
    {
        FieldEncryption.Configure(new FieldEncryptor(Convert.ToBase64String(new byte[32])));
    }
}
