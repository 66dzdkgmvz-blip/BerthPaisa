# BerthPaisa — Backup and Recovery Guide

Created by Berth and VP · © VP 2026. All Rights Reserved.

BerthPaisa keeps your data only on your computer, encrypted. There is no cloud copy and no vendor who can reset your password. That makes your own backups, password and recovery key the only way back if something goes wrong. Please read this once.

## The four things that protect your data

| | What it is | Where it lives | What it can do |
|---|---|---|---|
| **Workspace password** | What you type to unlock | Your memory or a password manager | Unlock on this computer |
| **Recovery key** | 32 characters shown once when the workspace is created | Printed or in a password manager, **not** next to your backups | Unlock and set a new password if you forget it |
| **Checkpoints** | Automatic encrypted copies of the database | On this computer, inside the workspace folder | Undo a bad import, upgrade or restore |
| **Backups** (`.bpbackup`) | One encrypted file with everything, protected by a backup password | Wherever you save it: external drive, another computer, cloud storage you trust | Bring everything back on this or another computer |

If you lose **both** the password and the recovery key, the data can't be recovered by anyone. That's by design: it's what makes the encryption meaningful.

## Making a backup

1. Open **Settings → Backup** and choose **Back up now…**.
2. Choose a **backup password** (at least 12 characters). It's separate from your workspace password, so the backup can be opened on a new computer. Write it down.
3. Choose where to save the file.

BerthPaisa reopens the finished file and verifies every part before saving it under its final name. The status line confirms it with transaction and document counts. A reminder appears after the number of days you choose (default 30). Keep at least one backup **away from this computer**.

The backup contains all accounts, transactions, budgets, bills, goals, cards, loans, investments, scenarios, import history, settings and documents for that workspace. It doesn't include the demo workspace.

## Restoring

**On a new or rebuilt computer:**
1. Install BerthPaisa.
2. On the first screen, choose **Restore from a backup**, pick the file and enter its backup password. You'll see what it contains (date, counts) before anything happens.
3. Set a password for this computer. A **new recovery key** is shown; record it. The old recovery key doesn't carry over.

**Going back to an earlier backup on the same computer:**
1. Unlock the workspace and open **Settings → Backup → Restore from backup…**.
2. Enter the backup's password and your current workspace password.
3. Review and confirm. BerthPaisa locks, keeps the current data in the workspace's `quarantine` folder and a `pre-restore` checkpoint, then installs the backup. If anything goes wrong, the current data is put back unchanged.

A backup made by a newer version of BerthPaisa can't be opened by an older one; update the app first.

## Forgot your password

On the unlock screen choose **Forgot password?**, enter your recovery key and set a new password. Your data and recovery key keep working.

## Checkpoints and repairs

- **When checkpoints are made:**
  - Automatically before every upgrade, import and backup restore.
  - Manually from **Settings → Recovery → Create checkpoint**.
  - The most recent 5 are kept by default; you can change this.
- **Check integrity** (Settings → Recovery):
  - Reads and authenticates every encrypted page.
  - Checks relationships: transfer pairs, split totals, reimbursements, and that every document file is present.
- **If the workspace won't open or fails its check:**
  1. Use **Recovery** on the unlock screen to restore a checkpoint.
  2. If that doesn't help, restore a backup.
  - Nothing is ever deleted by a restore; the replaced data is kept in `quarantine`.
- **To undo a spreadsheet import,** use **Spreadsheet Center → Import history → Undo import**, rather than restoring a whole checkpoint.

## Moving data out

- **Reports and the Spreadsheet Center** export CSV, Excel or PDF for the profiles you've selected. Exported files are **not encrypted**; store them carefully.
- **Documents → Save copy** writes an unencrypted copy of a stored document.

## What uninstalling does

Uninstalling removes the program (`%LOCALAPPDATA%\BerthPaisaApp`) and its shortcuts only. Your data in `%LOCALAPPDATA%\BerthPaisa\Data` stays. To remove data too, make a final backup if you want one, then delete that folder yourself.
