package net.kdt.pojavlaunch;

import android.content.Intent;
import android.graphics.Color;
import android.graphics.Typeface;
import android.os.Bundle;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;

import androidx.appcompat.app.AppCompatActivity;

import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * HVMC's native ChromeOS landing screen.
 *
 * The upstream Amethyst launcher remains the Minecraft runtime configuration
 * surface for this first integration milestone. Game launch is guarded again
 * by HvmcLaunchSession, which performs device authorization and account leasing.
 */
public final class HvmcHomeActivity extends AppCompatActivity {
    private final ExecutorService worker = Executors.newSingleThreadExecutor();
    private TextView status;
    private Button play;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        getWindow().setStatusBarColor(Color.rgb(17, 24, 39));
        getWindow().setNavigationBarColor(Color.rgb(17, 24, 39));
        getWindow().getDecorView().setSystemUiVisibility(0);

        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setGravity(Gravity.CENTER_HORIZONTAL);
        root.setPadding(dp(28), dp(28), dp(28), dp(24));
        root.setBackgroundColor(Color.rgb(17, 24, 39));

        TextView brand = new TextView(this);
        brand.setText("HVMC");
        brand.setTextColor(Color.rgb(255, 190, 40));
        brand.setTextSize(34);
        brand.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        brand.setGravity(Gravity.CENTER);
        root.addView(brand, matchWrap());

        TextView subtitle = new TextView(this);
        subtitle.setText("SCHOOL LAUNCHER");
        subtitle.setTextColor(Color.rgb(203, 213, 225));
        subtitle.setTextSize(12);
        subtitle.setLetterSpacing(0.18f);
        subtitle.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams subtitleParams = matchWrap();
        subtitleParams.topMargin = dp(4);
        root.addView(subtitle, subtitleParams);

        View spacer = new View(this);
        root.addView(spacer, new LinearLayout.LayoutParams(1, 0, 1));

        TextView welcome = new TextView(this);
        welcome.setText("Klaar om te spelen?");
        welcome.setTextColor(Color.WHITE);
        welcome.setTextSize(26);
        welcome.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        welcome.setGravity(Gravity.CENTER);
        root.addView(welcome, matchWrap());

        TextView description = new TextView(this);
        description.setText("HVMC controleert automatisch de toestemming en gebruikt de centraal beheerde Minecraft-installatie.");
        description.setTextColor(Color.rgb(203, 213, 225));
        description.setTextSize(15);
        description.setGravity(Gravity.CENTER);
        description.setLineSpacing(dp(4), 1f);
        LinearLayout.LayoutParams descriptionParams = matchWrap();
        descriptionParams.topMargin = dp(12);
        root.addView(description, descriptionParams);

        status = new TextView(this);
        status.setText("Verbindingsstatus controleren…");
        status.setTextColor(Color.rgb(253, 230, 138));
        status.setTextSize(14);
        status.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams statusParams = matchWrap();
        statusParams.topMargin = dp(24);
        root.addView(status, statusParams);

        play = new Button(this);
        play.setText("OPEN MINECRAFT");
        play.setTextSize(15);
        play.setAllCaps(false);
        play.setOnClickListener(v -> {
            play.setEnabled(false);
            Intent intent = new Intent(this, LauncherActivity.class);
            startActivity(intent);
            play.setEnabled(true);
        });
        LinearLayout.LayoutParams playParams = matchWrap();
        playParams.topMargin = dp(20);
        root.addView(play, playParams);

        Button refresh = new Button(this);
        refresh.setText("Status vernieuwen");
        refresh.setAllCaps(false);
        refresh.setOnClickListener(v -> refreshStatus());
        LinearLayout.LayoutParams refreshParams = matchWrap();
        refreshParams.topMargin = dp(8);
        root.addView(refresh, refreshParams);

        View bottomSpacer = new View(this);
        root.addView(bottomSpacer, new LinearLayout.LayoutParams(1, 0, 1));

        TextView footer = new TextView(this);
        footer.setText("Beheerd door je school • HVMC");
        footer.setTextColor(Color.rgb(148, 163, 184));
        footer.setTextSize(12);
        footer.setGravity(Gravity.CENTER);
        root.addView(footer, matchWrap());

        setContentView(root);
        refreshStatus();
    }

    private void refreshStatus() {
        status.setText("Verbindingsstatus controleren…");
        worker.execute(() -> {
            String message;
            int color;
            try {
                AccountPoolClient pool = new AccountPoolClient(getApplicationContext());
                boolean authorized = pool.hasDeviceToken() && pool.isAuthorized();
                message = authorized
                        ? "Dit apparaat is gekoppeld aan HVMC."
                        : "Dit apparaat moet nog aan HVMC worden gekoppeld.";
                color = authorized ? Color.rgb(134, 239, 172) : Color.rgb(253, 230, 138);
            } catch (SecurityException blocked) {
                message = "Dit apparaat is geblokkeerd. Neem contact op met je begeleider.";
                color = Color.rgb(252, 165, 165);
            } catch (Exception error) {
                message = "HVMC kan de server niet bereiken. Controleer de internetverbinding.";
                color = Color.rgb(252, 165, 165);
            }
            final String result = message;
            final int resultColor = color;
            runOnUiThread(() -> {
                if (!isFinishing()) {
                    status.setText(result);
                    status.setTextColor(resultColor);
                }
            });
        });
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }

    private LinearLayout.LayoutParams matchWrap() {
        return new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
    }

    @Override protected void onDestroy() {
        worker.shutdownNow();
        super.onDestroy();
    }
}
