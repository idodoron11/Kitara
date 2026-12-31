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

## Library

**Library**:
A named collection of **Tracks** with its own database, **Library settings** and folder; one library is open at a time.
_Avoid_: collection, database, catalogue

**Track**:
One entry in a **Library**: a file, one sub-track of a cue sheet, or a stream.
_Avoid_: song, file, item, entry

**Section**:
The part of the **Library** a **Track** belongs to: Music, Inbox, Podcasts, Audiobooks, Video or Radio.
_Avoid_: category, library type

**Field**:
One named value of a **Track**, such as Artist or Play count, identified by its **Field code**.
_Avoid_: attribute, property, column, tag

**Field code**:
The permanent number that identifies a **Field**; it never changes once given.
_Avoid_: tag code, field id

**Tag**:
A value as a file stores it; a **Field** holds the **Library**'s copy of it.
_Avoid_: metadata, field

**Derived field**:
A read-only **Field** that Kitara computes from other **Fields**.
_Avoid_: computed field

**Scan**:
Adding the files under chosen folders to a **Library**; opening a file plays it without adding it.
_Avoid_: import, sync

**Multi-value field**:
A **Field** that holds an ordered list of values, such as several artists or genres.
_Avoid_: list tag, split field

**Not written**:
The state of a **Track** whose tag change is saved in the **Library** but not yet in its file.
_Avoid_: dirty, pending, unsaved

**Dead link**:
A **Track** whose file is gone while the drive or share it lived on is present.
_Avoid_: missing track, broken link, orphan

**Not accessible**:
The state of a **Track** whose drive or share is missing; it is never treated as a **Dead link**.
_Avoid_: offline, unavailable, missing

**Play event**:
One counted play or skip of a **Track**, kept in its play history.
_Avoid_: scrobble, listen, history entry

## Now Playing

**Now Playing list**:
The ordered list of **Entries** Kitara plays from; each **Library** has one.
_Avoid_: queue, playlist, playing tracks

**Entry**:
One place in the **Now Playing list**, holding a **Track** or a file outside the **Library**; the same Track may be several Entries.
_Avoid_: item, row

**Queued entry**:
An **Entry** added with Queue Next or Queue Album Next, or moved among such Entries, that has not played yet; it plays before the normal order continues. Queue Last adds ordinary Entries.
_Avoid_: queue item, pending track

**Skip list**:
The **Entries** that Next, Previous and shuffle pass over; unlike the "skip when shuffling" **Field**, it belongs to the **Now Playing list**, not to the **Track**.
_Avoid_: skip flag

**Upcoming entries**:
The **Entries** after the playing one.
_Avoid_: up next, remaining tracks

**Played entries**:
The **Entries** before the playing one that the **Now Playing list** still keeps.
_Avoid_: history, recently played

**Crossfade**:
The overlap of two **Tracks** where the next one starts by itself: it begins a set time before the playing one ends, which falls silent while the new one rises. The new **Track** is the playing one from the start of the overlap. Without it, one follows the other without a gap. A **Track** that the user starts while another plays can overlap that one in the same way, if a **Preference** says so.
_Avoid_: transition, blend, mix

**Exclusive mode**:
The way of playing in which Kitara has the output device for itself, from the start of playback until it stops, also while paused: no other program can use it. The device runs at the sample rate of the playing **Track**, so what is in a mono or stereo file reaches it unchanged when the volume is full and the equaliser is off or flat; or, if the user chose that, at one fixed rate that **Tracks** are resampled to, all or only those with a higher one. Before a **Track** that is sent at another rate there is a short gap, and no **Crossfade**. When another program uses the device, or the device does not allow it, Kitara plays on it in shared mode instead and says so; it tries again when playback next starts from stop. In shared mode, the way of playing without exclusive mode, the system mixes Kitara's sound with that of other programs at the rate set for the device.
_Avoid_: bit-perfect mode, hog mode, WASAPI mode

**Equaliser preset**:
A named curve of the equaliser: a pre-amplifier and the gain of each of 10 or 15 bands. Kitara comes with a set of them, which cannot be changed. The user's own are files, and one takes the place of Kitara's with the same name. A curve that is no preset is the manual one. A **Track** can name a preset of its own, which then goes before the one the user chose; the user can also have it chosen by the **Track**'s genre.
_Avoid_: equaliser profile, sound mode, equaliser setting

## Layout

**Region**:
One of the fixed areas of a window that holds panels, such as the left sidebar, the main panel or the bottom panel.
_Avoid_: dock, pane, area

**Panel**:
One self-contained part of the window the user can place in a **Region**, such as Playing Tracks, Lyrics or the status bar.
_Avoid_: element, widget, view

**Panel group**:
One or more **Panels** sharing one place in a **Region**, shown as tabs or as a stack with a selector; one of them is selected.
_Avoid_: slot, panel tab, stack

**Panel arrangement**:
Which **Panel groups** each **Region** holds, in order; a **Panel** in no **Region** is not shown.
_Avoid_: layout, docking, panel layout

**Tab override**:
A tab's choice to show or hide a **Region** regardless of the **Panel arrangement**.
_Avoid_: per-tab layout, tab setting

## Commands and appearance

**Command**:
An action Kitara performs that can be run by name from a menu, a **Hotkey**, a header-bar button or a plugin.
_Avoid_: action, ApplicationCommand, menu command

**Hotkey**:
A key gesture bound to a **Command**; it works only while Kitara has focus unless it is marked global.
_Avoid_: shortcut, keyboard shortcut, key binding

**Main menu**:
The full menu tree: File, Edit, View, Controls, Tools and Help. On macOS it is the global menu bar.
_Avoid_: menu bar (outside macOS), app menu

**Title button**:
The app's name with a down arrow in the header bar, right of the **Menu button**; it opens the **Main menu**.
_Avoid_: app menu button, title

**Menu button**:
The three-bar button at the header bar's left; it opens the **Quick menu**, not the **Main menu**.
_Avoid_: hamburger, main menu button

**Quick menu**:
The short menu the **Menu button** opens: shortcuts to arranging panels, preferences, the theme list, the other player modes and the Now Playing Assistant.
_Avoid_: hamburger menu, caption menu

**Theme**:
A named set of colours and metrics that decides how Kitara looks; Kitara Light and Kitara Dark are built in.
_Avoid_: skin, colour scheme

**Theme mode**:
The rule that picks the active **Theme**: one fixed Theme, Follow system, or Schedule.
_Avoid_: appearance mode, colour mode
