package dev.luotsi.proof;

import android.app.Activity;
import android.os.Bundle;
import android.view.View;
import android.widget.Button;

public final class ProofActivity extends Activity implements View.OnClickListener {
    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        Button button = new Button(this);
        button.setText("READY");
        button.setOnClickListener(this);
        setContentView(button);
    }

    @Override public void onClick(View view) {
        ((Button) view).setText("CONFIRMED");
    }
}
