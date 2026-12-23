; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
MFG001 | MainframeEngine.Serialization | Error | [Export] member is not accessible
MFG002 | MainframeEngine.Serialization | Error | [Export] type is not serializable
MFG003 | MainframeEngine.Serialization | Error | [Signal] event is not accessible
MFG004 | MainframeEngine.Serialization | Error | Duplicate scene type name
MFG005 | MainframeEngine.Serialization | Error | Invalid serialized migration
MFG006 | MainframeEngine.Serialization | Error | Node or resource type is not accessible
MFG007 | MainframeEngine.Networking | Error | Invalid [Replicated] member
MFG008 | MainframeEngine.Networking | Error | Invalid [Rpc] method
MFG009 | MainframeEngine.Networking | Error | Too many [Replicated] members
MFG010 | MainframeEngine.Serialization | Error | Translatable [Export] is not text
MFG011 | MainframeEngine.Serialization | Error | Invalid [AnimationMethod] method
MFG012 | MainframeEngine.Content | Error | Invalid pack key
MFG013 | MainframeEngine.Ecs | Error | Invalid [System] method
MFG014 | MainframeEngine.Ecs | Error | Invalid [System] parameter
MFG015 | MainframeEngine.Ecs | Error | Capturing lambda in a system
MFG016 | MainframeEngine.Ecs | Error | Tag with data
MFG017 | MainframeEngine.Ecs | Error | Invalid [Component] struct
MF2001 | MainframeEngine.Determinism | Warning | Random numbers without the run's seed
MF2002 | MainframeEngine.Upgrade | Info | Node subclass (2.0 readiness)
MF2003 | MainframeEngine.Upgrade | Info | Per-node frame logic (2.0 readiness)
MF2004 | MainframeEngine.Upgrade | Info | Node looked up by path (2.0 readiness)
MF2005 | MainframeEngine.Upgrade | Info | [Signal] event (2.0 readiness)
MF2006 | MainframeEngine.Upgrade | Info | Node group (2.0 readiness)
MF2007 | MainframeEngine.Upgrade | Info | PackedScene.Instantiate (2.0 readiness)
