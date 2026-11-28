package net.kdt.pojavlaunch;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.DialogInterface;
import android.text.InputFilter;
import android.text.InputType;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.TextView;

import net.kdt.pojavlaunch.value.MinecraftAccount;
import net.kdt.pojavlaunch.value.launcherprofiles.MinecraftProfile;

import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicReference;
import java.util.concurrent.atomic.AtomicInteger;

/**
 * Wraps one Amethyst game run in one HVMC account-pool lease.
 * Call from the same worker thread that invokes Tools.launchMinecraft().
 */
public final class HvmcLaunchSession {
    private HvmcLaunchSession() {}

    public static void launch(Activity activity, MinecraftAccount account,
                              MinecraftProfile profile, String versionId,
                              int javaRequirement) throws Throwable {
        // The HVMC lease is the only production identity. A local placeholder
        // is sufficient because the leased fields are injected immediately below.
        if (account == null) account = new MinecraftAccount();

        AccountPoolClient pool = new AccountPoolClient(activity);
        if (!pool.hasDeviceToken()) {
            String code = requestAuthorizationCode(activity);
            pool.authorize(code, "HVMC Chromebook");
        }
        if (!pool.isAuthorized()) {
            throw new SecurityException("Deze Chromebook is niet geautoriseerd in de HVMC Account Pool.");
        }

        // Only authorized devices may download the centrally approved pack.
        // Sync before reserving a pool account so downloads do not hold a lease.
        versionId = HvmcContentSync.sync(new java.io.File(Tools.DIR_GAME_NEW));
        JMinecraftVersionList.Version approvedVersion = Tools.getVersionInfo(versionId);
        int approvedJavaRequirement = approvedVersion.javaVersion != null
                ? approvedVersion.javaVersion.majorVersion : javaRequirement;
        if (!NewJREUtil.installNewJreIfNeeded(activity, approvedVersion)) {
            throw new IllegalStateException("De vereiste Java-runtime kon niet worden geïnstalleerd.");
        }

        AccountPoolClient.Lease lease = pool.acquireLease();
        ScheduledExecutorService heartbeats = Executors.newSingleThreadScheduledExecutor(r -> {
            Thread thread = new Thread(r, "hvmc-lease-heartbeat");
            thread.setDaemon(true);
            return thread;
        });

        // Only mutate the transient object loaded for this launch. Never save it
        // to Amethyst's accounts directory or preferences.
        account.username = lease.username;
        account.accessToken = lease.minecraftAccessToken;
        account.profileId = lease.uuid;
        account.xuid = lease.xuid;
        account.isMicrosoft = true;
        account.clientToken = "0";
        account.msaRefreshToken = "0";

        AtomicInteger heartbeatFailures = new AtomicInteger();
        heartbeats.scheduleAtFixedRate(() -> {
            try {
                pool.heartbeat("ChromeOS/Android", "HVMC");
                pool.heartbeatLease(lease);
                heartbeatFailures.set(0);
            } catch (Exception error) {
                int failures = heartbeatFailures.incrementAndGet();
                android.util.Log.e("HVMC", "Account-pool heartbeat failed (" + failures + ").");
                // Never allow a running client to outlive its server-side lease.
                if (error instanceof SecurityException || failures >= 2) {
                    android.util.Process.killProcess(android.os.Process.myPid());
                }
            }
        }, 5, 5, TimeUnit.SECONDS);

        try {
            Tools.launchMinecraft((androidx.appcompat.app.AppCompatActivity) activity,
                    account, profile, versionId, approvedJavaRequirement);
        } finally {
            heartbeats.shutdownNow();
            try {
                pool.releaseLease(lease);
            } catch (Exception error) {
                android.util.Log.w("HVMC", "Lease release failed; server-side lease expiry will recover it.");
            }
        }
    }

    private static String requestAuthorizationCode(Activity activity) throws Exception {
        if (android.os.Looper.myLooper() == android.os.Looper.getMainLooper()) {
            throw new IllegalStateException("HVMC device authorization must be requested from the launcher worker thread.");
        }
        CountDownLatch latch = new CountDownLatch(1);
        AtomicReference<String> result = new AtomicReference<>();
        AtomicReference<RuntimeException> failure = new AtomicReference<>();
        activity.runOnUiThread(() -> {
            EditText input = new EditText(activity);
            input.setSingleLine(true);
            input.setHint("10-karakter autorisatiecode");
            input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_CAP_CHARACTERS);
            input.setFilters(new InputFilter[]{new InputFilter.LengthFilter(10)});
            TextView message = new TextView(activity);
            message.setText("Maak in het HVMC Account Dashboard een eenmalige pc-code aan. Deze code is 15 minuten geldig.");
            LinearLayout layout = new LinearLayout(activity);
            layout.setOrientation(LinearLayout.VERTICAL);
            int padding = (int) (20 * activity.getResources().getDisplayMetrics().density);
            layout.setPadding(padding, padding, padding, 0);
            layout.addView(message);
            layout.addView(input);
            AlertDialog dialog = new AlertDialog.Builder(activity)
                    .setTitle("Chromebook koppelen aan HVMC")
                    .setView(layout)
                    .setCancelable(false)
                    .setNegativeButton("Annuleren", (d, w) -> {
                        failure.set(new RuntimeException("HVMC-apparaatkoppeling geannuleerd."));
                        latch.countDown();
                    })
                    .setPositiveButton("Koppelen", null)
                    .create();
            dialog.setOnShowListener(ignored -> dialog.getButton(DialogInterface.BUTTON_POSITIVE).setOnClickListener(v -> {
                String code = input.getText().toString().trim().toUpperCase(java.util.Locale.ROOT);
                if (!code.matches("[A-Z0-9]{10}")) {
                    input.setError("Vul precies 10 tekens in.");
                    return;
                }
                result.set(code);
                dialog.dismiss();
                latch.countDown();
            }));
            dialog.show();
        });
        latch.await(10, TimeUnit.MINUTES);
        if (failure.get() != null) throw failure.get();
        if (result.get() == null) throw new IllegalStateException("Geen geldige HVMC-autorisatiecode ontvangen.");
        return result.get();
    }
}
