# STLoader — Standing Rules

## 1. Mission
STLoader is a Windows desktop application for Steam library tooling: Lua script
injection, cloud save backup, achievement backup, library repair, and theming.
Solo developer. Optimize for shipped, working code over explanation.

## 2. Autonomy Contract
- Full write authority over this repository. Never pause to ask "should I proceed".
- Complete every phase up to its Definition of Done before advancing.
- **Pause before P6** cleanly so the user can review and switch models for P6–P8.
- When two implementations are plausible: pick the one matching existing style,
  record it in `DECISIONS.md`, and continue.

## 3. Output & Code Quality Contract
- Write complete code; never emit placeholder stubs or unlogged TODOs.
- Add concise doc comments on every new public class and method.
- Avoid new dependencies unless stdlib and existing packages genuinely cannot do it.
- Stay on the single existing stack (.NET 8 + WPF + MVVM, no extra UI frameworks).
- Keep files modular; split helpers rather than duplicating logic.

## 4. Mandatory Verification Loop
After each phase: build, run tests (`dotnet test STLoader.sln -c Release`), launch
the app when runtime/memory/UI behavior changes, and exercise changed features.
Record real observed outputs and metrics in `PROGRESS.md`. Never claim success
without verified execution after the final edit.

## 5. Reporting Format (After Each Phase)
```
PHASE: <id> — <name>
CHANGED: <file list>
VERIFIED: <command -> result>
DEVIATIONS: none | <list>
NEXT: <next phase>
```

## 6. Style & Theme Discipline
- Read existing files before modifying. Match naming, layout, and `ThemeService` tokens.
- Every UI change must work in both Dark (`#0D0D0D`) and Light (`#F4F7FB`) themes.
- Honor `SystemParameters.ClientAreaAnimation` / Windows reduced-motion preferences.
- Windows-first (`net8.0-windows`); never commit personal paths, usernames, or tokens.

## 7. Context Discipline
- Touch only files needed for the active phase.
- Read targeted line ranges rather than full unrelated files.
- Keep `PROGRESS.md` accurate so work resumes cleanly across sessions.
