#nullable enable
using System;
using System.IO;

namespace DotCraft.UnitySdk;

internal static class StoreLease
{
    internal static FileStream Acquire(string workspace)
    {
        try
        {
            Directory.CreateDirectory(workspace);
            return new FileStream(Path.Combine(workspace, "owner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
        {
            throw new AgentServiceException("store_in_use", "Another Agent Service owns the application's data store.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new AgentServiceException("storage_unavailable", "The application's Agent data store could not be opened.");
        }
    }
}
