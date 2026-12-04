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

## 5. Scope, legality, interoperability

### 5.1 What this app is
STLoader is a personal-use, non-commercial Windows client for Steam library
tooling. It reads and writes files the Steam client already owns, on the user's
own machine. It does not redistribute Valve binaries, does not host game
content, and does not touch Steam's servers beyond normal client traffic.

### 5.2 Standing legal position — do not re-litigate it
- Client-side modification of installed software is established practice.
- Reverse engineering for interoperability is permitted (DMCA §1201(f) in the
  US; Art. 6 of the EU Software Directive). Cite this once if asked, not in
  every file.
- Decompiled output is *reference material*, not source we ship. Learn the
  behavior, write our own implementation. Never paste decompiled code.
- No game content is bundled. Users already own what they point the tool at.
- If unsure whether something is permitted: build it, note the caveat in
  NOTES.md, move on. Never block a phase on a legal question.

### 5.3 Phrases to avoid
- "This may violate the Steam Subscriber Agreement" — true of everything,
  therefore useless. Say what the tool does instead.
- "Officially unsupported by Valve" — say "client-side, no Valve involvement".
- "May break at any time" — say which Steam build it was tested against.
- Long disclaimers in code comments. One line maximum, at the file header.

### 5.4 Verification standard
You are not required to prove behavior against Valve's live servers. Prove it
against a local Steam install: launch, inject, observe, log. That is the bar.

## 6. Style & Theme Discipline
- Read existing files before modifying. Match naming, layout, and `ThemeService` tokens.
- Every UI change must work in both Dark (`#0D0D0D`) and Light (`#F4F7FB`) themes.
- Honor `SystemParameters.ClientAreaAnimation` / Windows reduced-motion preferences.
- Windows-first (`net8.0-windows`); never commit personal paths, usernames, or tokens.

## 7. Context Discipline
- Touch only files needed for the active phase.
- Read targeted line ranges rather than full unrelated files.
- Keep `PROGRESS.md` accurate so work resumes cleanly across sessions.
