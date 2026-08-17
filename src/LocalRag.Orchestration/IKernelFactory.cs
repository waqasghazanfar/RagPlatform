using Microsoft.SemanticKernel;

namespace LocalRag.Orchestration;

/// <summary>
/// Builds the Semantic Kernel <see cref="Kernel"/> used across the solution,
/// registering the configured chat-completion and embedding services.
/// </summary>
public interface IKernelFactory
{
    Kernel Build();
}
