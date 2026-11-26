using System.Collections.Generic;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Hosting.Commands;

/// <summary>
/// Owns command cleanup and argument-copy credit.
/// </summary>
public class CommandContext : ArgumentCopyAllowance
{
    public CommandContext(
        IReadOnlyList<FileDescriptor> descriptorsToClose,
        IReadOnlyList<FileDescriptor> borrowedDescriptors,
        CommandAllocationBudget allocationBudget,
        long reservedArgumentCharacters)
        : base(allocationBudget, reservedArgumentCharacters)
    {
        DescriptorsToClose = descriptorsToClose;
        BorrowedDescriptors = borrowedDescriptors;
    }

    public IReadOnlyList<FileDescriptor> DescriptorsToClose { get; }
    public IReadOnlyList<FileDescriptor> BorrowedDescriptors { get; }

    public static CommandContext CreateIndependent(
        FileDescriptor stdIn, FileDescriptor stdOut, FileDescriptor stdErr,
        IReadOnlyList<FileDescriptor> borrowedDescriptors) =>
        new(BuildDescriptorsToClose(stdIn, stdOut, stdErr, borrowedDescriptors), borrowedDescriptors,
            new CommandAllocationBudget(), reservedArgumentCharacters: 0);

    public CommandContext CreateChild(
        CommandInvocation parent, FileDescriptor stdIn, FileDescriptor stdOut, FileDescriptor stdErr)
    {
        var borrowedDescriptors = new DescriptorHandleCollector(new List<FileDescriptor>(BorrowedDescriptors));
        borrowedDescriptors.Add(parent.StdIn);
        borrowedDescriptors.Add(parent.StdOut);
        borrowedDescriptors.Add(parent.StdErr);

        var owned = BuildDescriptorsToClose(stdIn, stdOut, stdErr, borrowedDescriptors.Descriptors);
        borrowedDescriptors.Add(stdIn);
        borrowedDescriptors.Add(stdOut);
        borrowedDescriptors.Add(stdErr);
        return CreateChildContext(owned, borrowedDescriptors.Descriptors);
    }

    /// <summary>
    /// Creates fresh copy credit under the same cumulative budget with the supplied ownership and borrowed handles.
    /// </summary>
    public virtual CommandContext CreateChildContext(
        IReadOnlyList<FileDescriptor> descriptorsToClose,
        IReadOnlyList<FileDescriptor> borrowedDescriptors) =>
        new(descriptorsToClose, borrowedDescriptors, AllocationBudget, reservedArgumentCharacters: 0);

    public static IReadOnlyList<FileDescriptor> BuildDescriptorsToClose(
        FileDescriptor stdIn, FileDescriptor stdOut, FileDescriptor stdErr,
        IReadOnlyList<FileDescriptor> borrowedDescriptors)
    {
        var descriptors = new List<FileDescriptor>(3);
        AddDescriptor(stdIn);
        AddDescriptor(stdOut);
        AddDescriptor(stdErr);
        return descriptors;

        void AddDescriptor(FileDescriptor descriptor)
        {
            if (descriptor.Id <= FileDescriptor.StdErr.Id || descriptor.IsDevNull
                || IsBorrowed(descriptor) || descriptors.Contains(descriptor))
                return;
            descriptors.Add(descriptor);
        }

        bool IsBorrowed(FileDescriptor descriptor)
        {
            foreach (var borrowed in borrowedDescriptors)
                if (borrowed == descriptor)
                    return true;
            return false;
        }
    }
}
