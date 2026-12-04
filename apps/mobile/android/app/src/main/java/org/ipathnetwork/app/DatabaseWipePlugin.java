package org.ipathnetwork.app;

import com.getcapacitor.JSObject;
import com.getcapacitor.Plugin;
import com.getcapacitor.PluginCall;
import com.getcapacitor.PluginMethod;
import com.getcapacitor.annotation.CapacitorPlugin;

// The offline database plugin deletes a file only after it has opened it, which needs the right key. When that cannot be done (the key is gone, the file
// is damaged) the wipe must still remove the file: Context.deleteDatabase deletes it and its journal and WAL files without opening anything.
@CapacitorPlugin(name = "DatabaseWipe")
public class DatabaseWipePlugin extends Plugin {
    @PluginMethod
    public void deleteDatabase(PluginCall call) {
        String name = call.getString("name");
        if (name == null || !name.matches("[A-Za-z0-9_]+[.]db")) {
            call.reject("invalid name");
            return;
        }

        boolean existed = getContext().getDatabasePath(name).exists();
        getContext().deleteDatabase(name);
        JSObject result = new JSObject();
        result.put("deleted", !getContext().getDatabasePath(name).exists());
        result.put("existed", existed);
        call.resolve(result);
    }
}
