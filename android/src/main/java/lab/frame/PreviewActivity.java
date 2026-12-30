package lab.frame;

import android.app.Activity;
import android.os.Bundle;

public final class PreviewActivity extends Activity {
    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        setContentView(new TileSurface(this));
    }
}
