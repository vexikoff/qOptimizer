qOptimizer is a modular performance optimizer for Rust servers.

All modules are disabled by default. When disabled, the plugin does not run timers or entity hooks.

Modules:
- fps: lowers fps.limit after the server has been empty for a configured number of minutes, restores it when a player connects.
- gc: schedules gc.collect on an interval, optionally only when online is below a threshold. Manual gc command has a cooldown.
- ai: freezes ai.think and ai.move on an empty server, restores them when a player connects.
- wild: removes wild BaseAnimalNPC entities farther than a configured radius from players. Does not touch horses, livestock or player-owned animals.
- save: changes server.saveinterval. Restores the original value on disable or unload.
- turret: shuts down AutoTurret entities farther than a configured radius from players and starts them when players approach. Restores state on disable or unload.
- budget: scales entity frame budget convars for electrical, turret scanning, traps and growables. Restores original values on disable or unload.

Commands:
- /qopt status
- /qopt enable <module>
- /qopt disable <module>
- /qopt gc
Console equivalent: qopt ...

Permissions:
- qoptimizer.use: allows status.
- qoptimizer.admin: allows enable, disable and manual gc.

Safety:
- Original convar values are snapshotted before changes.
- Changes are reverted on module disable and plugin unload.
- Dangerous modules are disabled by default.
- Commands have a short cooldown, manual gc has a longer cooldown.
