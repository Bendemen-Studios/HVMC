package net.kdt.pojavlaunch;

import android.app.Activity;
import android.util.Log;

import com.google.android.play.core.appupdate.AppUpdateInfo;
import com.google.android.play.core.appupdate.AppUpdateManager;
import com.google.android.play.core.appupdate.AppUpdateManagerFactory;
import com.google.android.play.core.install.model.AppUpdateType;
import com.google.android.play.core.install.model.UpdateAvailability;

/**
 * Uses Google Play's signed package update channel. ChromeOS school devices
 * should receive production builds through Managed Google Play; Play controls
 * installation and signing. This class never sideloads APKs or downloads an
 * executable from GitHub.
 */
public final class HvmcChromeOsUpdates {
    private static final String TAG = "HVMC-Update";
    private static final int REQUEST_CODE = 8431;
    private static boolean checkedThisProcess = false;
    private static AppUpdateManager manager;

    private HvmcChromeOsUpdates() {}

    public static synchronized void check(Activity activity) {
        if (checkedThisProcess || activity == null || activity.isFinishing()) return;
        checkedThisProcess = true;
        try {
            manager = AppUpdateManagerFactory.create(activity.getApplicationContext());
            manager.getAppUpdateInfo().addOnSuccessListener(info -> handle(activity, info))
                    .addOnFailureListener(error -> Log.i(TAG,
                            "Google Play updatecontrole niet beschikbaar; Managed Google Play blijft leidend."));
        } catch (Exception error) {
            Log.w(TAG, "Google Play updatecontrole kon niet starten.", error);
        }
    }

    private static void handle(Activity activity, AppUpdateInfo info) {
        if (activity.isFinishing()) return;
        if (info.updateAvailability() == UpdateAvailability.DEVELOPER_TRIGGERED_UPDATE_IN_PROGRESS) {
            try {
                manager.startUpdateFlowForResult(info, AppUpdateType.IMMEDIATE, activity, REQUEST_CODE);
            } catch (Exception error) {
                Log.w(TAG, "Bestaande Play-update kon niet worden hervat.", error);
            }
            return;
        }
        if (info.updateAvailability() != UpdateAvailability.UPDATE_AVAILABLE) return;
        if (!info.isUpdateTypeAllowed(AppUpdateType.IMMEDIATE)) {
            Log.i(TAG, "Nieuwe versie beschikbaar; installatie wordt door Google Play/ schoolbeheer afgehandeld.");
            return;
        }
        try {
            manager.startUpdateFlowForResult(info, AppUpdateType.IMMEDIATE, activity, REQUEST_CODE);
        } catch (Exception error) {
            Log.w(TAG, "Play-updateflow niet beschikbaar; Managed Google Play blijft leidend.", error);
        }
    }

    public static void onResume(Activity activity) {
        if (manager == null) return;
        try {
            manager.getAppUpdateInfo().addOnSuccessListener(info -> {
                if (info.installStatus() == com.google.android.play.core.install.model.InstallStatus.DOWNLOADED) {
                    manager.completeUpdate();
                }
            });
        } catch (Exception error) {
            Log.w(TAG, "Play-update status kon niet worden opgehaald.", error);
        }
    }
}
