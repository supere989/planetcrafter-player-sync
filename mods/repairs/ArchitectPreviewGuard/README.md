# Architect Preview Guard 1.0.2

PlayerSync 1.2.1 and later own the preview hook when loaded. In that case the standalone guard logs its deferral and stays inactive.

For The Planet Crafter with BepInEx 5 and ARCHITECT 1.6.2. Install only on the PC showing the GetGhostGameObject exception. No host install is needed for a guest's display fix.

In r2modman import the local ZIP. In Vortex use Install From File, select BepInEx (plugins) if prompted, enable and deploy. For manual installation put ArchitectPreviewGuard.dll under BepInEx/plugins. Use one installation method. Restart the game.

The guard changes the GetGhostGameObject getter call in memory so an expired Unity component behaves like a missing preview. It leaves ARCHITECT.dll, placement rules, inventories, saves and network messages untouched. Missing or different ARCHITECT versions leave the guard inactive.

Check BepInEx/LogOutput.log for "Active for ARCHITECT 1.6.2". Place a chest, cancel a second placement and reopen the build menu. Check the HUD and confirm no new exception at ARCHITECT.StructuredDeployment.ReflectionHelper.GetGhostGameObject. The first expired preview logs expiredPreviewsSkipped.

To undo, disable or remove ArchitectPreviewGuard in the same manager, redeploy if applicable and restart. For manual installs remove only the guard DLL with the game closed.
