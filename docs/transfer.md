# Export and import between instances

Groups, packages, profiles, update policies and maintenance windows can be exported to a file and imported into another
ODM instance: from a test instance (INT) to production (PRD), back, or into a separate environment. In the UI:
**System → Export/Import** (export: operators and administrators; import: administrators only).

## What a bundle contains

| Object | Exported | Not exported |
| --- | --- | --- |
| Group | name, description, rules, catch-all settings | members (they follow from the rules on the target) |
| Package | name, description, kind, settings, required packages (by name); PSADT: **all versions with their ZIP files** | assignments, installation state |
| Profile | name, description, packages in order with version policy (pinned version by label) | assignments |
| Update policy | name, description, scope, restart rule, **group targets** (by group name) | device targets |
| Maintenance window | name, days, start, duration, time zone, **group targets** (by group name) | device targets |

Secrets are referenced by name only (`{{secret:NAME}}`); their values never leave the instance. A package that uses a
secret can only be imported where a secret with that name exists; the values may differ (e.g. another proxy password).

The bundle is a ZIP with `manifest.json` (format `odm-transfer`, format version, ODM version, export time, sections) and
the PSADT files under `files/<sha256>.zip`.

## Export

Choose a kind on the left and select objects in the list; the numbers show how many of each kind are selected. The search
applies to the kind shown (name and description). **Selected** lists everything that goes into the file.

What a selected object needs is selected automatically (column *Needed by*): the packages of a profile, required
packages, the groups of a policy or window. You can deselect it; it then has to exist on the target instance already,
otherwise the import refuses the objects that need it.

## Import

1. Choose the file and **Check**. Nothing changes yet; ODM shows every object of the file with its state:
   - **New**: does not exist here (matched by name, case-insensitive). Preselected.
   - **Changed**: exists with different content; the details say what differs. Not preselected: select what should be
     overwritten.
   - **Same**: nothing to do.
   - **Not possible**: e.g. a missing secret, a package of another kind or platform with the same name, a PSADT version
     that exists here with different content, or a required object that is neither here nor in the file.
2. Selecting an object also selects what it needs from the file if it is new here.
3. **Import**. The result lists every object as created, updated, unchanged or failed.

Rules on import:

- Sections are imported in order: groups, packages, profiles, policies and windows. An object whose requirement is
  missing or failed is not imported.
- Packages: the settings are overwritten; repository packages get a new revision when the settings change, which rolls
  out to their assigned devices as usual. PSADT versions that do not exist here are added with their original upload
  time, so "latest version" keeps its meaning; existing versions are never replaced. Every file is checked against its
  checksum and validated like an upload.
- Profiles: the package list is replaced. Pinned versions must exist here or come with the file.
- Policies and windows: the group targets are replaced by those of the file; targets of single devices stay.
- Nothing is deleted: objects that exist here but not in the file stay unchanged.
- Export and import are recorded in the audit log.

A bundle from a newer ODM with a newer format version is refused; update the target instance first.

## Security

A package runs as SYSTEM/root on every assigned device. Importing is therefore reserved to administrators and always
goes through the preview. Treat bundle files like the packages they contain: only import files from instances you
trust. Bundles are not signed (see the known gaps in [security.md](security.md)).
