using System.Runtime.InteropServices;

// Every P/Invoke in this assembly loads Windows system libraries only from System32, never from the application folder.
// (A per-user install folder is writable by the user, so a planted DLL there must never be picked up.)
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
