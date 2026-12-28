package net.osa.osenginemobile;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.content.pm.ApplicationInfo;
import android.content.res.ColorStateList;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.Gravity;
import android.view.View;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.TextView;
import android.widget.Toast;

import java.io.IOException;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.HashSet;
import java.util.Locale;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

public final class TerminalsActivity extends Activity {
    private final Handler handler = new Handler(Looper.getMainLooper());
    private final ExecutorService worker = Executors.newSingleThreadExecutor();
    /** one reader per VPS (the CPU load is the difference between two readings of the same VPS) */
    private final java.util.Map<String, VpsSnapshotReader> readers = new java.util.HashMap<>();
    private ProfileStore profile;
    private final Runnable refresh = this::loadSnapshot;
    private TextView status;
    private LinearLayout sections;
    private boolean loading;
    private boolean visible;
    private long vpsRamTotal;
    private boolean preview;
    /** the last snapshot of every VPS (shown dimmed when the VPS cannot be read any more) */
    private final java.util.Map<String, VpsSnapshot> lastSnapshots = new java.util.LinkedHashMap<>();
    private java.util.Map<String, String> problems = new java.util.HashMap<>();
    private final Set<String> restartingServices = new HashSet<>();
    private boolean unavailable;
    /** the open positions and the profit of the day are keyed by the terminal key, the services being restarted by "vps:service" */
    /** Per terminal: open positions and the profit of today (absent until the first answer). */
    private static final class Stats { int open; int longs = -1; int shorts = -1; double profit; double month; boolean stale;
        /** day and month result in money (whatever the display mode is), the capital of the terminal and when it was read */
        double dayAbs; double monthAbs; double capital = Double.NaN; long capitalTime; }
    private final java.util.Map<String, Stats> stats = new java.util.HashMap<>();
    private McpBridge bridge;
    /** true after the "not connected" picture was drawn, so the retry every few seconds does not redraw it */
    private boolean drawnDisconnected;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        setContentView(R.layout.activity_terminals);
        ScreenLayout.apply(this, 760);
        status = findViewById(R.id.server_status);
        sections = findViewById(R.id.sections_container);
        profile = new ProfileStore(this);
        findViewById(R.id.settings_button).setOnClickListener(view ->
            startActivity(new Intent(this, SettingsActivity.class)));
        ((BarScrollView) findViewById(R.id.scroll_root)).setOnPullListener(this::refreshNow);
        preview =(getApplicationInfo().flags & ApplicationInfo.FLAG_DEBUGGABLE) != 0
            && getIntent().getBooleanExtra("preview_terminals", false);
        if (preview) {
            lastSnapshots.put(TerminalKey.FIRST_VPS, previewSnapshot());
            for (VpsSnapshot.Terminal demo : lastSnapshots.get(TerminalKey.FIRST_VPS).terminals) {
                Stats sample = new Stats();
                sample.open = 5; sample.longs = 3; sample.shorts = 2; sample.profit = 12.5; sample.month = -40.25;
                sample.dayAbs = 125; sample.monthAbs = -402.5; sample.capital = 10000;
                stats.put(demo.key(), sample);
            }
            renderAll();
            status.setText(R.string.terminal_preview);
            return;
        }
        status.setText(RemoteSsh.host() == null ? getString(R.string.status_not_connected)
            : RemoteSsh.host() + " · SSH");
    }

    @Override
    protected void onResume() {
        super.onResume();
        visible = true;
        if (!preview) handler.post(refresh);
    }

    @Override
    protected void onPause() {
        visible = false;
        handler.removeCallbacks(refresh);
        super.onPause();
    }

    @Override
    protected void onDestroy() {
        worker.shutdownNow();
        super.onDestroy();
    }

    /** the VPS shown on the screen: those with an address (or already connected); the first one when nothing is set up yet */
    private java.util.List<String> configuredVps() {
        java.util.List<String> result = new java.util.ArrayList<>();
        for (String id : profile.ids())
            if (!profile.host(id).isEmpty() || RemoteSsh.isConnected(id)) result.add(id);
        if (result.isEmpty()) result.add(TerminalKey.FIRST_VPS);
        return result;
    }

    /** pull to refresh: read everything again right now */
    private void refreshNow() {
        if (preview || loading) return;
        status.setText(R.string.terminal_loading);
        handler.removeCallbacks(refresh);
        loadSnapshot();
    }

    private void loadSnapshot() {
        handler.removeCallbacks(refresh);
        if (!visible || loading) return;
        java.util.List<String> vps = configuredVps();
        if (!RemoteSsh.isConnected()) {
            // nothing connected: the sections show what was seen last (dimmed) and a button to connect each VPS;
            // the app reconnects by itself, so look again every few seconds and read the data as soon as the link is back
            if (!drawnDisconnected && (!lastSnapshots.isEmpty() || vps.size() > 1)) renderAll();
            drawnDisconnected = true;
            status.setText(R.string.status_not_connected);
            handler.postDelayed(refresh, 3_000);
            return;
        }
        drawnDisconnected = false;
        loading = true;
        worker.execute(() -> {
            // step 1: resources and the list of terminals of every VPS, shown at once
            java.util.Map<String, VpsSnapshot> fresh = new java.util.LinkedHashMap<>();
            java.util.Map<String, String> failed = new java.util.HashMap<>();
            for (String id : vps) {
                if (!RemoteSsh.isConnected(id)) continue;
                VpsSnapshotReader reader = readers.get(id);
                if (reader == null) { reader = new VpsSnapshotReader(id); readers.put(id, reader); }
                try {
                    fresh.put(id, reader.read());
                } catch (Exception e) {
                    failed.put(id, e.getMessage() == null ? "ошибка" : e.getMessage());
                }
            }
            runOnUiThread(() -> {
                if (!visible || isDestroyed()) return;
                lastSnapshots.putAll(fresh);
                problems = failed;
                renderAll();
            });
            // step 2: open positions and the profit of the day (a request to every terminal), drawn when they are in
            for (VpsSnapshot snapshot : fresh.values()) loadStats(snapshot);
            runOnUiThread(() -> {
                loading = false;
                if (!visible || isDestroyed()) return;
                renderAll();
                handler.postDelayed(refresh, 10_000);
            });
        });
    }

    /** Open positions (sum over the robots) and today profit of every active terminal; failures keep old values. */
    private void loadStats(VpsSnapshot snapshot) {
        try { if (bridge == null) bridge = new McpBridge(this); }
        catch (Exception e) { return; }
        String mode = DayProfit.mode(this);
        for (VpsSnapshot.Terminal terminal : snapshot.terminals) {
            if (!"active".equals(terminal.state)) continue;
            try {
                java.util.Map<String, Object> result = bridge.callBatch(terminal.key(),
                    McpBridge.call("bot_get_list", null),
                    McpBridge.call("bot_journal_get_equity", new org.json.JSONObject().put("chart_type", mode)),
                    McpBridge.call("bot_journal_get_open_positions", null));
                Object list = result.get("bot_get_list");
                Object equity = result.get("bot_journal_get_equity");
                if (!(list instanceof org.json.JSONObject) || !(equity instanceof org.json.JSONObject)) { markStale(terminal.key()); continue; }
                org.json.JSONArray bots = ((org.json.JSONObject) list).optJSONArray("bots");
                org.json.JSONArray points = ((org.json.JSONObject) equity).optJSONArray("points");
                if (bots == null) { markStale(terminal.key()); continue; }
                Stats value = new Stats();
                // long / short split of the open positions; unknown (-1) when that answer did not come.
                // A grid (FS200) on one ticker counts as one position, test positions (emulator, TestPaper) are not counted.
                Object opened = result.get("bot_journal_get_open_positions");
                org.json.JSONArray rows = opened instanceof org.json.JSONObject
                    ? ((org.json.JSONObject) opened).optJSONArray("positions") : null;
                OpenPositionCount count = OpenPositionCount.of(bots, rows);
                value.open = count.total;
                value.longs = count.longs;
                value.shorts = count.shorts;
                AlertCenter.setEmulatorBots(terminal.key(), OpenPositionCount.emulatorBots(bots));
                value.profit = points == null ? 0 : DayProfit.today(points);
                value.month = points == null ? 0 : DayProfit.thisMonth(points);
                // the summary needs the result in money: the same curve when the mode is «Абсолют», else one more request
                org.json.JSONArray money = points;
                if (!DayProfit.ABSOLUTE.equals(mode)) {
                    try {
                        Object absolute = bridge.callBatch(terminal.key(), McpBridge.call("bot_journal_get_equity",
                            new org.json.JSONObject().put("chart_type", DayProfit.ABSOLUTE))).get("bot_journal_get_equity");
                        money = absolute instanceof org.json.JSONObject
                            ? ((org.json.JSONObject) absolute).optJSONArray("points") : null;
                    } catch (Exception e) { money = null; }
                }
                value.dayAbs = money == null ? Double.NaN : DayProfit.today(money);
                value.monthAbs = money == null ? Double.NaN : DayProfit.thisMonth(money);
                // the capital changes slowly: read it once a minute, keep the previous value in between
                Stats previous;
                synchronized (stats) { previous = stats.get(terminal.key()); }
                if (previous != null) { value.capital = previous.capital; value.capitalTime = previous.capitalTime; }
                if (System.currentTimeMillis() - value.capitalTime > 60_000) {
                    double capital = loadCapital(terminal.key());
                    if (!Double.isNaN(capital)) { value.capital = capital; value.capitalTime = System.currentTimeMillis(); }
                }
                synchronized (stats) { stats.put(terminal.key(), value); }
            } catch (Exception ignored) { markStale(terminal.key()); }   // keep the previous numbers, shown dimmed
        }
    }

    /** the money on the portfolios of all connections of the terminal ("Средства сейчас"); NaN when it could not be read */
    private double loadCapital(String key) {
        try {
            Object response = bridge.callBatch(key, McpBridge.call("server_management_get_list", null))
                .get("server_management_get_list");
            if (!(response instanceof org.json.JSONArray)) return Double.NaN;
            org.json.JSONArray servers = (org.json.JSONArray) response;
            double total = 0;
            boolean any = false;
            for (int i = 0; i < servers.length(); i++) {
                org.json.JSONObject server = servers.optJSONObject(i);
                if (server == null || server.optString("type").isEmpty()) continue;
                Object value = bridge.callBatch(key, McpBridge.call("server_instance_get_portfolios",
                    new org.json.JSONObject().put("type", server.optString("type")).put("number", server.optInt("number"))))
                    .get("server_instance_get_portfolios");
                if (!(value instanceof org.json.JSONObject)) continue;
                org.json.JSONArray items = ((org.json.JSONObject) value).optJSONArray("portfolios");
                if (items == null) continue;
                for (int j = 0; j < items.length(); j++) {
                    org.json.JSONObject item = items.optJSONObject(j);
                    if (item == null || "FinamVirtual".equals(item.optString("number"))) continue;
                    double current = item.optDouble("valueCurrent", Double.NaN);
                    if (Double.isNaN(current)) continue;
                    total += current;
                    any = true;
                }
            }
            return any ? total : Double.NaN;
        } catch (Exception e) { return Double.NaN; }
    }

    private void markStale(String key) {
        synchronized (stats) { Stats value = stats.get(key); if (value != null) value.stale = true; }
    }

    /** One section per VPS: its name (when there are several), its resources and its terminals, or a button to connect it. */
    private void renderAll() {
        java.util.List<String> vps = configuredVps();
        boolean several = vps.size() > 1;
        sections.removeAllViews();
        StringBuilder hosts = new StringBuilder();
        String firstProblem = null;
        for (String id : vps) {
            View section = getLayoutInflater().inflate(R.layout.item_vps_section, sections, false);
            TextView title = section.findViewById(R.id.vps_title);
            TextView state = section.findViewById(R.id.vps_state);
            TextView connect = section.findViewById(R.id.vps_connect);
            View body = section.findViewById(R.id.vps_body);
            boolean connected = RemoteSsh.isConnected(id);
            String problem = problems.get(id);
            VpsSnapshot snapshot = lastSnapshots.get(id);
            if (several) {
                title.setVisibility(View.VISIBLE);
                title.setText(profile.name(id));
                if (!(sections.getChildCount() > 0)) ((LinearLayout.LayoutParams) title.getLayoutParams()).topMargin = dp(18);
            }
            if (connected && RemoteSsh.host(id) != null) {
                if (hosts.length() > 0) hosts.append(", ");
                hosts.append(RemoteSsh.host(id));
            }
            if (problem != null && firstProblem == null) firstProblem = problem;
            if (snapshot == null) {
                // one connected VPS keeps the placeholders of the resource panel until the first reading arrives
                body.setVisibility(connected && !several ? View.VISIBLE : View.GONE);
                if (several || !connected) {
                    state.setVisibility(View.VISIBLE);
                    state.setText(connected ? getString(R.string.terminal_loading)
                        : getString(R.string.vps_not_connected, profile.host(id).isEmpty() ? "—" : profile.host(id)));
                }
                if (!connected) {
                    connect.setVisibility(View.VISIBLE);
                    connect.setOnClickListener(view -> startActivity(new Intent(this, MainActivity.class)
                        .putExtra(MainActivity.EXTRA_VPS, id)));
                }
            } else {
                boolean available = !preview ? connected && problem == null : true;
                if (several && (!connected || problem != null)) {
                    state.setVisibility(View.VISIBLE);
                    state.setText(!connected ? getString(R.string.vps_connection_lost) : problem);
                    if (!connected) {
                        connect.setVisibility(View.VISIBLE);
                        connect.setOnClickListener(view -> startActivity(new Intent(this, MainActivity.class)
                            .putExtra(MainActivity.EXTRA_VPS, id)));
                    }
                }
                fillSection(section, snapshot, available, several);
            }
            sections.addView(section);
        }
        if (!preview) {
            if (firstProblem != null) status.setText(firstProblem);
            else status.setText((hosts.length() == 0 ? getString(R.string.status_not_connected) : hosts + " · SSH")
                + (hosts.length() == 0 ? "" : " · " + new SimpleDateFormat("HH:mm:ss", Locale.getDefault()).format(new Date())));
        }
    }

    private void fillSection(View section, VpsSnapshot snapshot, boolean available, boolean several) {
        unavailable = !available;
        vpsRamTotal = snapshot.ramTotal;
        ((TextView) section.findViewById(R.id.cpu_value)).setText("CPU  " + percent(snapshot.cpuPercent));
        ((TextView) section.findViewById(R.id.ram_value)).setText("RAM  " + percent(snapshot.ramPercent));
        ((TextView) section.findViewById(R.id.disk_value)).setText("Диск  " + percent(snapshot.diskPercent));
        ((ProgressBar) section.findViewById(R.id.cpu_bar)).setProgress(
            Double.isNaN(snapshot.cpuPercent) ? 0 : (int) Math.round(snapshot.cpuPercent));
        ((ProgressBar) section.findViewById(R.id.ram_bar)).setProgress(
            Double.isNaN(snapshot.ramPercent) ? 0 : (int) Math.round(snapshot.ramPercent));
        ((ProgressBar) section.findViewById(R.id.disk_bar)).setProgress(
            Double.isNaN(snapshot.diskPercent) ? 0 : (int) Math.round(snapshot.diskPercent));
        ((TextView) section.findViewById(R.id.cpu_total)).setText(snapshot.cores > 0 ? coresText(snapshot.cores) : "");
        ((TextView) section.findViewById(R.id.ram_total)).setText(snapshot.ramTotal > 0 ? gigabytes(snapshot.ramTotal) : "");
        ((TextView) section.findViewById(R.id.disk_total)).setText(snapshot.diskTotal > 0 ? gigabytes(snapshot.diskTotal) : "");
        fillSummary(section.findViewById(R.id.summary_panel), snapshot);
        LinearLayout terminalList = section.findViewById(R.id.terminal_list);
        terminalList.removeAllViews();
        if (snapshot.terminals.isEmpty()) {
            TextView empty = label(getString(R.string.terminal_empty), 14, R.color.text_secondary);
            terminalList.addView(empty);
            return;
        }
        for (VpsSnapshot.Terminal terminal : snapshot.terminals) {
            if (available && RemoteSsh.isConnected(terminal.vpsId)) AlertCenter.ensureStream(this, terminal.key());
            terminalList.addView(card(terminal));
        }
    }

    /**
     * The totals of the terminals of one VPS: how many are running, the open positions (long / short), the capital and the
     * result of the day and of the month. In the mode «Абсолют» the results are money; in the percent modes they are the
     * percent of the total capital (the percent per contract has no meaning for a sum, so it is shown like the deposit one).
     */
    private void fillSummary(LinearLayout panel, VpsSnapshot snapshot) {
        panel.removeAllViews();
        int running = 0, open = 0, longs = 0, shorts = 0, known = 0;
        boolean splitKnown = true, stale = false, capitalKnown = false;
        double capital = 0, day = 0, month = 0;
        boolean resultKnown = true;
        for (VpsSnapshot.Terminal terminal : snapshot.terminals) {
            if ("active".equals(terminal.state)) running++;
            Stats value;
            synchronized (stats) { value = stats.get(terminal.key()); }
            if (value == null) continue;
            known++;
            open += value.open;
            if (value.longs >= 0) { longs += value.longs; shorts += value.shorts; } else splitKnown = false;
            if (value.stale || unavailable) stale = true;
            if (!Double.isNaN(value.capital)) { capital += value.capital; capitalKnown = true; }
            if (Double.isNaN(value.dayAbs) || Double.isNaN(value.monthAbs)) resultKnown = false;
            else { day += value.dayAbs; month += value.monthAbs; }
        }
        String mode = DayProfit.mode(this);
        boolean money = DayProfit.ABSOLUTE.equals(mode);
        panel.addView(summaryRow("Терминалов подключено", running + "/" + snapshot.terminals.size(), R.color.text_primary));
        LinearLayout positions = summaryRow("Открытых позиций", known == 0 ? "—" : String.valueOf(open), R.color.text_primary);
        if (known > 0 && splitKnown) {
            TextView split = (TextView) positions.getChildAt(1);
            split.setText(open + "   ");
            TextView longText = label(String.valueOf(longs), 14, R.color.connected);
            TextView slash = label(" / ", 14, R.color.text_secondary);
            TextView shortText = label(String.valueOf(shorts), 14, R.color.loss);
            positions.addView(longText);
            positions.addView(slash);
            positions.addView(shortText);
        }
        panel.addView(positions);
        panel.addView(summaryRow("Капитал", capitalKnown ? groups(capital) : "—", R.color.text_primary));
        boolean percentOk = money || (capitalKnown && capital > 0);
        panel.addView(summaryRow("За день", resultText(day, capital, money, resultKnown && known > 0 && percentOk),
            resultColor(day, resultKnown && known > 0 && percentOk)));
        panel.addView(summaryRow("За месяц", resultText(month, capital, money, resultKnown && known > 0 && percentOk),
            resultColor(month, resultKnown && known > 0 && percentOk)));
        if (stale) panel.setAlpha(0.45f); else panel.setAlpha(1f);
    }

    private LinearLayout summaryRow(String name, String value, int color) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(0, dp(3), 0, dp(3));
        TextView left = label(name, 14, R.color.text_secondary);
        row.addView(left, new LinearLayout.LayoutParams(0, -2, 1));
        TextView right = label(value, 16, color);
        right.setTypeface(null, android.graphics.Typeface.BOLD);
        row.addView(right);
        return row;
    }

    private String resultText(double value, double capital, boolean money, boolean known) {
        if (!known) return "—";
        return money ? DayProfit.format(value, DayProfit.ABSOLUTE) : DayProfit.format(value / capital * 100, DayProfit.DEPOSIT);
    }

    private int resultColor(double value, boolean known) {
        return !known || Math.abs(value) < 0.005 ? R.color.text_primary : value > 0 ? R.color.connected : R.color.loss;
    }

    /** 12 345.67 */
    private String groups(double value) {
        return String.format(Locale.US, "%,.2f", value).replace(',', ' ');
    }

    /** journalTab: 0 «Эквити» (chart), 1 «Открытые позиции»; the zone opens that journal tab of the terminal. */
    private View statZone(String big, String caption, int color, int journalTab,
                          VpsSnapshot.Terminal terminal) {
        LinearLayout zone = new LinearLayout(this);
        zone.setOrientation(LinearLayout.VERTICAL);
        zone.setGravity(Gravity.CENTER);
        zone.setBackgroundResource(R.drawable.input_background);
        zone.setOnClickListener(view -> openRobots(terminal, "Журнал", journalTab));
        zone.setContentDescription((journalTab == 1 ? "Открытые позиции " : "Профит за день ") + terminal.shownName());
        TextView number = label(big, big.length() > 7 ? 18 : 26, color);
        number.setTypeface(null, android.graphics.Typeface.BOLD);
        number.setGravity(Gravity.CENTER);
        number.setSingleLine(true);
        zone.addView(number, new LinearLayout.LayoutParams(-2, -2));
        TextView text = label(caption, 11, R.color.text_secondary);
        text.setGravity(Gravity.CENTER);
        zone.addView(text, new LinearLayout.LayoutParams(-2, -2));
        return zone;
    }

    /** the tile of the result for a period ("за день" / "за месяц"): the number is coloured by its sign, null while unknown */
    private View profitZone(Double profit, String period, boolean old, String mode, VpsSnapshot.Terminal terminal) {
        int color = profit == null || Math.abs(profit) < 0.005 ? R.color.text_primary
            : profit > 0 ? R.color.connected : R.color.loss;
        View zone = statZone(profit == null ? "—" : DayProfit.format(profit, mode),
            period + " · " + (old ? "старые данные" : DayProfit.label(mode).toLowerCase(Locale.ROOT)), color, 0, terminal);
        if (old) zone.setAlpha(0.45f);
        return zone;
    }

    private View card(VpsSnapshot.Terminal terminal) {
        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setPadding(dp(16), dp(12), dp(16), dp(12));
        card.setBackgroundResource(R.drawable.input_background);
        LinearLayout.LayoutParams cardParams = new LinearLayout.LayoutParams(-1, -2);
        cardParams.bottomMargin = dp(10);
        card.setLayoutParams(cardParams);
        TextView name = label(terminal.shownName(), 20, R.color.text_primary);
        name.setTypeface(null, android.graphics.Typeface.BOLD);
        card.addView(name, new LinearLayout.LayoutParams(-1, -2));
        // three zones under the name: open positions | profit of the day | open / restart
        LinearLayout header = new LinearLayout(this);
        header.setOrientation(LinearLayout.HORIZONTAL);
        header.setGravity(Gravity.CENTER_VERTICAL);
        LinearLayout.LayoutParams headerParams = new LinearLayout.LayoutParams(-1, -2);
        headerParams.topMargin = dp(6);
        card.addView(header, headerParams);
        Stats value;
        synchronized (stats) { value = stats.get(terminal.key()); }
        String mode = DayProfit.mode(this);
        boolean old = value != null && (value.stale || unavailable);
        View openZone = statZone(value == null ? "—" : String.valueOf(value.open),
            old ? "открытых · старые данные" : "открытых позиций", R.color.text_primary, 1, terminal);
        // under the total, smaller: how many of them are long (green) and short (red)
        if (value != null && value.longs >= 0) {
            LinearLayout split = new LinearLayout(this);
            split.setGravity(Gravity.CENTER);
            TextView longs = label(String.valueOf(value.longs), 13, R.color.connected);
            TextView slash = label(" / ", 13, R.color.text_secondary);
            TextView shorts = label(String.valueOf(value.shorts), 13, R.color.loss);
            split.addView(longs);
            split.addView(slash);
            split.addView(shorts);
            LinearLayout.LayoutParams splitParams = new LinearLayout.LayoutParams(-2, -2);
            splitParams.topMargin = dp(10);
            ((LinearLayout) openZone).addView(split, splitParams);
        }
        if (old) openZone.setAlpha(0.45f);
        // the open positions tile is as tall as the two profit tiles (day, then month under it)
        header.addView(openZone, new LinearLayout.LayoutParams(0, dp(164), 1));
        LinearLayout profits = new LinearLayout(this);
        profits.setOrientation(LinearLayout.VERTICAL);
        header.addView(profits, new LinearLayout.LayoutParams(0, -2, 1.25f));
        profits.addView(profitZone(value == null ? null : value.profit, "за день", old, mode, terminal),
            new LinearLayout.LayoutParams(-1, dp(78)));
        LinearLayout.LayoutParams monthParams = new LinearLayout.LayoutParams(-1, dp(78));
        monthParams.topMargin = dp(8);
        profits.addView(profitZone(value == null ? null : value.month, "за месяц", old, mode, terminal), monthParams);
        LinearLayout actions = new LinearLayout(this);
        actions.setOrientation(LinearLayout.VERTICAL);
        LinearLayout.LayoutParams actionsParams = new LinearLayout.LayoutParams(dp(96), -2);
        actionsParams.leftMargin = dp(8);
        header.addView(actions, actionsParams);
        TextView open = label(getString(R.string.terminal_open_button), 14, R.color.text_primary);
        open.setGravity(Gravity.CENTER);
        open.setBackgroundResource(R.drawable.button_background);
        open.setContentDescription(getString(R.string.terminal_open_robots, terminal.shownName()));
        actions.addView(open, new LinearLayout.LayoutParams(-1, dp(36)));
        open.setOnClickListener(view -> openRobots(terminal));
        open.setEnabled(!preview);
        if (preview) open.setAlpha(0.45f);
        TextView restart = label(getString(R.string.terminal_restart_button), 14, R.color.orange);
        restart.setGravity(Gravity.CENTER);
        restart.setBackgroundResource(R.drawable.restart_outline);
        restart.setContentDescription(getString(R.string.terminal_restart_accessibility,
            terminal.shownName()));
        restart.setTooltipText(getString(R.string.terminal_restart_accessibility,
            terminal.shownName()));
        LinearLayout.LayoutParams restartParams = new LinearLayout.LayoutParams(-1, dp(36));
        restartParams.topMargin = dp(5);
        actions.addView(restart, restartParams);
        restart.setOnClickListener(view -> confirmRestart(terminal));
        boolean canRestart = !preview && !unavailable
            && !restartingServices.contains(terminal.vpsId + ":" + terminal.service);
        restart.setEnabled(canRestart);
        if (!canRestart) restart.setAlpha(0.45f);

        String state;
        int stateColor = R.color.text_secondary;
        if (unavailable) {
            state = getString(R.string.terminal_state_inactive);
        } else if (restartingServices.contains(terminal.vpsId + ":" + terminal.service)) {
            state = getString(R.string.terminal_state_restarting);
            stateColor = R.color.orange;
        } else if ("active".equals(terminal.state)) {
            state = getString(R.string.terminal_state_active);
            stateColor = R.color.connected;
        } else if ("inactive".equals(terminal.state)) {
            state = getString(R.string.terminal_state_inactive);
        } else if ("failed".equals(terminal.state)) {
            state = getString(R.string.terminal_state_failed);
            stateColor = R.color.orange;
        } else if ("activating".equals(terminal.state)) {
            state = getString(R.string.terminal_state_starting);
        } else if ("deactivating".equals(terminal.state)) {
            state = getString(R.string.terminal_state_stopping);
        } else if ("reloading".equals(terminal.state)) {
            state = getString(R.string.terminal_state_reloading);
        } else {
            state = getString(R.string.terminal_state_other, terminal.state);
        }
        TextView stateLabel = label(state, 14, stateColor);
        LinearLayout.LayoutParams stateParams = new LinearLayout.LayoutParams(-1, -2);
        stateParams.topMargin = dp(5);
        card.addView(stateLabel, stateParams);
        addMetric(card, "CPU", percent(terminal.cpuPercent), terminal.cpuPercent);
        double ramPercent = vpsRamTotal > 0
            ? 100.0 * terminal.memoryBytes / vpsRamTotal : Double.NaN;
        addMetric(card, "RAM", memory(terminal.memoryBytes) + "  ·  "
            + percent(ramPercent) + " VPS", ramPercent);
        card.setContentDescription(getString(R.string.terminal_open_robots, terminal.shownName()));
        card.setClickable(true);
        card.setFocusable(true);
        card.setOnClickListener(view -> openRobots(terminal));
        return card;
    }

    private void openRobots(VpsSnapshot.Terminal terminal) {
        openRobots(terminal, null, 0);
    }

    private void openRobots(VpsSnapshot.Terminal terminal, String startPage, int journalTab) {
        if (preview) return;
        Intent intent = new Intent(this, RobotsActivity.class);
        intent.putExtra("terminal_name", terminal.key());
        // with several VPS the title tells which VPS the terminal is on
        intent.putExtra("terminal_title", configuredVps().size() > 1
            ? profile.name(terminal.vpsId) + " · " + terminal.shownName() : terminal.shownName());
        if (startPage != null) {
            intent.putExtra("start_page", startPage);
            intent.putExtra("journal_tab", journalTab);
        }
        startActivity(intent);
    }

    private void addMetric(LinearLayout card, String title, String value, double amount) {
        TextView text = label(title + "  " + value, 14, R.color.text_primary);
        LinearLayout.LayoutParams textParams = new LinearLayout.LayoutParams(-1, -2);
        textParams.topMargin = dp(10);
        card.addView(text, textParams);
        ProgressBar bar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        bar.setMax(100);
        bar.setProgress(Double.isNaN(amount) ? 0 : (int) Math.round(amount));
        bar.setProgressTintList(ColorStateList.valueOf(getColor(R.color.orange)));
        LinearLayout.LayoutParams barParams = new LinearLayout.LayoutParams(-1, dp(5));
        barParams.topMargin = dp(5);
        card.addView(bar, barParams);
    }

    private static VpsSnapshot previewSnapshot() {
        VpsSnapshot snapshot = new VpsSnapshot();
        snapshot.cpuPercent = 31.2;
        snapshot.ramPercent = 62.4;
        snapshot.diskPercent = 41.8;
        snapshot.ramTotal = 2L * 1024 * 1024 * 1024;
        VpsSnapshot.Terminal main = new VpsSnapshot.Terminal();
        main.name = "main";
        main.service = "osengine";
        main.state = "active";
        main.cpuPercent = 12.6;
        main.memoryBytes = 608L * 1024 * 1024;
        snapshot.terminals.add(main);
        VpsSnapshot.Terminal binance = new VpsSnapshot.Terminal();
        binance.name = "binance";
        binance.service = "osengine-binance";
        binance.state = "active";
        binance.cpuPercent = 18.4;
        binance.memoryBytes = 384L * 1024 * 1024;
        snapshot.terminals.add(binance);
        return snapshot;
    }

    private void confirmRestart(VpsSnapshot.Terminal terminal) {
        new AlertDialog.Builder(this)
            .setTitle(R.string.restart_confirm_title)
            .setMessage(getString(R.string.restart_confirm_message, terminal.shownName()))
            .setNegativeButton(R.string.cancel, null)
            .setPositiveButton(R.string.restart, (dialog, which) -> restart(terminal.vpsId, terminal.service))
            .show();
    }

    private void restart(String vpsId, String service) {
        if (!service.matches("osengine(?:-[a-z0-9-]+)?")) return;
        String restartKey = vpsId + ":" + service;
        restartingServices.add(restartKey);
        if (!lastSnapshots.isEmpty()) renderAll();
        status.setText(R.string.terminal_restarting);
        worker.execute(() -> {
            String message;
            try {
                RemoteSsh.run(vpsId, "systemctl restart " + service);
                message = getString(R.string.terminal_restart_started);
            } catch (IOException e) {
                message = getString(R.string.terminal_restart_failed, e.getMessage());
            }
            String finalMessage = message;
            runOnUiThread(() -> {
                if (isDestroyed()) return;
                restartingServices.remove(restartKey);
                Toast.makeText(this, finalMessage, Toast.LENGTH_LONG).show();
                if (visible) handler.post(refresh);
            });
        });
    }

    private TextView label(String value, int sp, int color) {
        TextView text = new TextView(this);
        text.setText(value);
        text.setTextSize(sp);
        text.setTextColor(getColor(color));
        return text;
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }

    private static String percent(double value) {
        return Double.isNaN(value) ? "—" : String.format(Locale.US, "%.1f%%", value);
    }

    private static String coresText(int cores) {
        int tail = cores % 100;
        String word = tail >= 11 && tail <= 14 ? "ядер" : cores % 10 == 1 ? "ядро"
            : cores % 10 >= 2 && cores % 10 <= 4 ? "ядра" : "ядер";
        return cores + " " + word;
    }

    private static String gigabytes(long bytes) {
        double gb = bytes / 1_073_741_824.0;
        return gb >= 100 ? String.format(Locale.US, "%.0f ГБ", gb) : String.format(Locale.US, "%.1f ГБ", gb);
    }

    private static String memory(long bytes) {
        return bytes <= 0 ? "—" : String.format(Locale.US, "%.0f MB", bytes / 1_048_576.0);
    }
}
