using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;

namespace Lokad.UnixTools.Tests;

/// <summary>Builds already-expanded arguments. Registry selection and consumer policy belong to each test.</summary>
internal static class TestInvocations
{
    internal static CommandInvocation BuildInvocation(string command, params string[] arguments) =>
        BuildInvocation(command, ShellPath.Root, arguments);

    internal static CommandInvocation BuildInvocation(string command, ShellPath currentDirectory, params string[] arguments) =>
        new(command, Array.ConvertAll(arguments, ShellValue.FromText), currentDirectory, [], null, null, null);

    internal static CommandInvocation BuildRawInvocation(string command, params ShellValue[] arguments) =>
        new(command, arguments, ShellPath.Root, [], null, null, null);
}
