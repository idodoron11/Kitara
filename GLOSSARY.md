# Kitara

Kitara is a cross-platform music player and library manager that reproduces MusicBee's behaviour. This glossary fixes the words used in its specs, tickets and code.

## Planning

**Release 1**:
The first release: the core player, meaning playback, the library and tagging, playlists, the main UI, built-in themes and the basic online lookups.
_Avoid_: MVP, v1

**Release 2**:
The release after **Release 1**: conversion, CD ripping and burning, device sync, and the features the specs mark as next or 1.x.
_Avoid_: Next, Release 1.x, Phase 2

**Later**:
In-scope work planned for after **Release 2**, including plugins and extension hosting.
_Avoid_: Phase 3, Phase 4, plugins tier

**Dropped**:
Behaviour of MusicBee that Kitara deliberately does not reproduce.
_Avoid_: out of scope, won't do

## Settings

**Preference**:
A choice the user makes in the preferences dialog that applies to every **Library**.
_Avoid_: option, config, application setting

**Library setting**:
A choice that belongs to one **Library** and moves with it, such as organisation rules or monitored folders.
_Avoid_: library preference, per-library option

**UI state**:
What Kitara remembers about its windows on its own, such as positions, splitter sizes, open tabs and the last preferences tab; safe to lose.
_Avoid_: session, dialog state, preference

**Default**:
The value a **Preference** or **Library setting** has until the user changes it; MusicBee's factory value unless Kitara deliberately differs.
_Avoid_: factory setting, initial value

**Portable mode**:
A way of running Kitara where all its data lives beside the executable instead of in the user's profile.
_Avoid_: portable install, USB mode
