# Transfer files between a PC and Android

Local folders and devices use the familiar copy and move commands. Supported directions include PC → Android, Android → PC, within one device and between two devices.

## Before you start

> Start with **Copy** and retain the source. Disconnecting or cancelling does not guarantee rollback of all items already processed in a device batch. A partial destination may remain.

Check free space and permissions at both ends. Transfers between devices can also require temporary space on the PC.

## Steps

1. In the file manager, select source files. Choose **Copy**, browse to the destination folder and choose **Paste**.
2. For a move, use **Cut** and Paste, or the move command with a folder destination.
3. For duplicate names, review Replace, Skip, Keep both or Cancel carefully. Keeping both is a safer first step for important data.
4. Wait for the progress result. To stop, choose **Cancel** and wait for cancellation to finish.

![Name conflict while copying to a device folder.](images/S29-a.png "Name conflict while copying to a device folder.")

![Cancelling a transfer in the actual progress window.](images/S29-b.png "Cancelling a transfer in the actual progress window.")

## Check the result

Before replacing a file, CryptoBook stages a copy and checks its size and SHA-256 hash. On the PC, the recovery journal protects the previous file. On MTP, the previous file keeps a backup name ending in **.bak** until the new file is verified. Allow space for both versions.

If the connection drops, check the paths shown in the message. Give the backup its original name if that name is free. If it is taken, compare both versions first. A **.tmp** file may contain an incomplete copy.

After copying, inspect the destination and open a sample file. Cross-source/device moves delete the source after verification, including folder composition and SHA-256 of accessible streams. This is not a promise of whole-batch rollback for remote operations.

## Cancel and return

After cancellation or connection loss, inspect both sides. Reconnect and compare files before retrying; retain the only usable copy.

## If it did not work

Resolve space, permission or connection problems, reconnect and retry only the necessary items. Local recovery journals and the Windows Recycle Bin do not automatically extend to Android.

## Related topics

- [Copy and move files](help:files.transfer)
- [Resolve name conflicts](help:files.conflicts)
- [Device capabilities and limits](help:devices.limits)
