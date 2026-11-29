using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// General Information about an assembly is controlled through the following
// set of attributes. Change these attribute values to modify the information
// associated with an assembly.
[assembly: AssemblyTitle("Open Tuner (ZR6TG)")]

// Stop WPF (loaded by the FFmpeg player library) from switching the process to
// DPI-aware: the layout is in fixed pixels and relies on Windows scaling the
// whole window. See app.manifest.
[assembly: System.Windows.Media.DisableDpiAwareness]
[assembly: AssemblyDescription("Modern DATV receiver frontend for Minitiouner, PicoTuner and compatible variants")]
[assembly: AssemblyConfiguration("")]
[assembly: AssemblyCompany("ZR6TG / M0CKE")]
[assembly: AssemblyProduct("Open Tuner (ZR6TG) Version M0CKE 1.6.2 Beta")]
[assembly: AssemblyCopyright("Copyright ©  2023 - Tom Van den Bon")]
[assembly: AssemblyTrademark("Open Tuner")]
[assembly: AssemblyCulture("")]

// Setting ComVisible to false makes the types in this assembly not visible
// to COM components.  If you need to access a type in this assembly from
// COM, set the ComVisible attribute to true on that type.
[assembly: ComVisible(true)]

// The following GUID is for the ID of the typelib if this project is exposed to COM
[assembly: Guid("67e11ee1-c5c9-4394-a35e-899be0bb45dc")]

// Version information for an assembly consists of the following four values:
//
//      Major Version
//      Minor Version
//      Build Number
//      Revision
//
// You can specify all the values or you can default the Build and Revision Numbers
// by using the '*' as shown below:
// [assembly: AssemblyVersion("1.6.2.0")]
[assembly: AssemblyVersion("1.6.2.0")]
[assembly: AssemblyFileVersion("1.6.2.0")]
