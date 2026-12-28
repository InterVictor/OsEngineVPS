package net.osa.osenginemobile;

import org.json.JSONArray;
import org.json.JSONObject;

import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;

/**
 * Open positions of a terminal counted as on the n8n dashboard and supervisor (tools/n8n-supervisor):
 * the levels of one grid robot (class FS200…) on one ticker and side are ONE position, and only when some level holds volume;
 * test positions (robots in the emulator, securities TestPaper) are not counted.
 */
final class OpenPositionCount {
    /** Classes of grid robots, as cfg.gridClasses of the supervisor. */
    static final String[] GRID_CLASSES = {"FS200"};

    int total, longs = -1, shorts = -1;

    private OpenPositionCount() { }

    /** Tab name of a position («Grid1tab0», «1 Robottab3») → name of its robot, as parentBot() of the supervisor. */
    static String parentBot(String tabName) {
        return String.valueOf(tabName == null ? "" : tabName).replaceFirst("^\\d+\\s+", "").replaceFirst("tab\\d+$", "");
    }

    static boolean isTestSecurity(String security) {
        return security != null && security.contains("TestPaper");
    }

    static boolean isGridClass(String className) {
        if (className == null) return false;
        for (String prefix : GRID_CLASSES) if (className.startsWith(prefix)) return true;
        return false;
    }

    /** Names of the robots running in the emulator (their alerts and positions are tests). */
    static Set<String> emulatorBots(JSONArray bots) {
        Set<String> names = new HashSet<>();
        if (bots == null) return names;
        for (int i = 0; i < bots.length(); i++) {
            JSONObject bot = bots.optJSONObject(i);
            if (bot != null && bot.optBoolean("emulator_is_on")) names.add(bot.optString("name"));
        }
        return names;
    }

    /**
     * bots: answer of bot_get_list; rows: positions of bot_journal_get_open_positions (null when that answer did not come:
     * then only the total is known, from the robots' counters, without the emulator robots and without grouping grids).
     */
    static OpenPositionCount of(JSONArray bots, JSONArray rows) {
        OpenPositionCount count = new OpenPositionCount();
        Map<String, JSONObject> byName = new HashMap<>();
        if (bots != null) for (int i = 0; i < bots.length(); i++) {
            JSONObject bot = bots.optJSONObject(i);
            if (bot != null) byName.put(bot.optString("name"), bot);
        }
        if (rows == null) {
            for (JSONObject bot : byName.values())
                if (!bot.optBoolean("emulator_is_on")) count.total += bot.optInt("open_positions_count");
            return count;
        }
        count.longs = 0;
        count.shorts = 0;
        Set<String> grids = new HashSet<>();
        for (int i = 0; i < rows.length(); i++) {
            JSONObject row = rows.optJSONObject(i);
            if (row == null) continue;
            String state = row.optString("state");
            if ("Done".equals(state) || "OpeningFail".equals(state)) continue;
            String security = row.optString("security_name");
            if (isTestSecurity(security)) continue;
            JSONObject bot = byName.get(parentBot(row.optString("bot_name")));
            if (bot != null && bot.optBoolean("emulator_is_on")) continue;
            String side = row.optString("side");
            if (bot != null && isGridClass(bot.optString("class_name"))) {
                // a level without volume is only a waiting limit order; the grid counts once per ticker and side
                if (!(row.optDouble("open_volume", 0) > 0)) continue;
                if (!grids.add(bot.optString("name") + "|" + security + "|" + side)) continue;
            }
            if ("Buy".equals(side)) count.longs++;
            else if ("Sell".equals(side)) count.shorts++;
            else continue;
            count.total++;
        }
        return count;
    }
}
