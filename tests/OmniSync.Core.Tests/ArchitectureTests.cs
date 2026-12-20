using System.Reflection;

namespace OmniSync.Core.Tests;

public class ArchitectureTests
{
    // El núcleo decide qué hacer; no debe poder tocar disco, red ni interfaz por su cuenta.
    [Fact]
    public void Core_only_references_the_base_library()
    {
        var references = Assembly.Load("OmniSync.Core").GetReferencedAssemblies();

        Assert.All(references, reference => Assert.True(
            reference.Name!.StartsWith("System", StringComparison.Ordinal) || reference.Name == "netstandard",
            $"OmniSync.Core no debe depender de {reference.Name}"));
    }
}
