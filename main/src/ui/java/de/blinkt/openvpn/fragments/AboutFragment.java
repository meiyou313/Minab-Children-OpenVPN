/*
 * Copyright (c) 2012-2016 Arne Schwabe
 * Distributed under the GNU GPL v2 with additional terms. For full terms see the file doc/LICENSE.txt
 */

package de.blinkt.openvpn.fragments;

import android.content.pm.PackageInfo;
import android.content.pm.PackageManager.NameNotFoundException;
import android.os.Bundle;
import android.view.LayoutInflater;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.ImageView;
import android.widget.TextView;

import androidx.core.content.ContextCompat;
import androidx.fragment.app.Fragment;

import de.blinkt.openvpn.R;
import de.blinkt.openvpn.minab.MinabProfileBus;
import de.blinkt.openvpn.minab.MinabUpdateChecker;

public class AboutFragment extends Fragment implements View.OnClickListener {

    private View mUpdateCard;
    private View mProgressRow;
    private View mUpdateNotesBox;
    private TextView mUpdateBadge;
    private TextView mUpdateStatus;
    private TextView mUpdateNotesLabel;
    private TextView mUpdateNotesBody;
    private Button mCheckButton;
    private Button mDownloadButton;
    private Button mAssetsButton;
    private TextView mFeaturesBody;
    private ImageView mFeaturesChevron;
    private String mInstalledVersion = "";
    private MinabUpdateChecker.CheckHandle mActiveCheckHandle;

    @Override
    public View onCreateView(LayoutInflater inflater, ViewGroup container,
                             Bundle savedInstanceState) {
        View v = inflater.inflate(R.layout.about, container, false);
        try {
            TextView ver = v.findViewById(R.id.version);
            String version;
            try {
                PackageInfo packageinfo = requireActivity().getPackageManager()
                        .getPackageInfo(requireActivity().getPackageName(), 0);
                version = packageinfo.versionName;
            } catch (NameNotFoundException e) {
                version = "—";
            }
            mInstalledVersion = version;
            if (ver != null) {
                ver.setText(getString(R.string.minab_about_version_badge, version));
            }

            mUpdateCard = v.findViewById(R.id.minab_about_update_card);
            mProgressRow = v.findViewById(R.id.minab_update_progress_row);
            mUpdateBadge = v.findViewById(R.id.minab_update_badge_pill);
            mUpdateStatus = v.findViewById(R.id.minab_update_status);
            mUpdateNotesBox = v.findViewById(R.id.minab_update_notes_box);
            mUpdateNotesLabel = v.findViewById(R.id.minab_update_notes_label);
            mUpdateNotesBody = v.findViewById(R.id.minab_update_notes_body);
            mCheckButton = v.findViewById(R.id.minab_about_check_update);
            mDownloadButton = v.findViewById(R.id.minab_about_download_btn);
            mAssetsButton = v.findViewById(R.id.minab_about_assets_btn);
            mFeaturesBody = v.findViewById(R.id.minab_about_text_view);
            mFeaturesChevron = v.findViewById(R.id.minab_about_features_chevron);

            View featuresHeader = v.findViewById(R.id.minab_about_features_header);
            if (featuresHeader != null && mFeaturesBody != null) {
                featuresHeader.setOnClickListener(view -> {
                    boolean show = mFeaturesBody.getVisibility() != View.VISIBLE;
                    mFeaturesBody.setVisibility(show ? View.VISIBLE : View.GONE);
                    if (mFeaturesChevron != null) {
                        mFeaturesChevron.animate().rotation(show ? 180f : 0f).setDuration(150L).start();
                    }
                });
            }

            if (mDownloadButton != null) {
                mDownloadButton.setOnClickListener(view ->
                        MinabUpdateChecker.openLatestApkDownload(requireContext()));
            }
            if (mAssetsButton != null) {
                mAssetsButton.setOnClickListener(view ->
                        MinabUpdateChecker.openLatestRelease(requireContext()));
            }

            // Cached background check on first display
            MinabUpdateChecker.check(requireActivity(), false, (latestTag, available) -> {
                if (!isAdded()) return;
                renderUpdateState(latestTag, available, false);
            });

            if (mCheckButton != null) {
                mCheckButton.setOnClickListener(view -> {
                    if (mActiveCheckHandle != null) cancelManualUpdateCheck();
                    else runManualUpdateCheck();
                });
            }

            Button githubBtn = v.findViewById(R.id.minab_about_github_btn);
            if (githubBtn != null) {
                githubBtn.setOnClickListener(view ->
                        MinabUpdateChecker.openUrl(requireContext(), MinabUpdateChecker.REPO_URL));
            }
            Button releasesBtn = v.findViewById(R.id.minab_about_releases_btn);
            if (releasesBtn != null) {
                releasesBtn.setOnClickListener(view ->
                        MinabUpdateChecker.openReleases(requireContext()));
            }
        } catch (Exception e) {
            android.util.Log.e("AboutFragment", "Minab: onCreateView failed", e);
        }
        return v;
    }

    private void cancelManualUpdateCheck() {
        if (mActiveCheckHandle != null) {
            mActiveCheckHandle.cancel();
            mActiveCheckHandle = null;
        }
        if (mCheckButton != null) {
            mCheckButton.setText(R.string.minab_check_update);
        }
        if (mProgressRow != null) mProgressRow.setVisibility(View.GONE);
        if (mUpdateStatus != null) {
            mUpdateStatus.setText(getString(R.string.cancel));
            mUpdateStatus.setTextColor(ContextCompat.getColor(requireContext(), R.color.minab_text_secondary));
            mUpdateStatus.setVisibility(View.VISIBLE);
        }
    }

    private void runManualUpdateCheck() {
        if (!isAdded()) return;
        if (mCheckButton != null) {
            mCheckButton.setEnabled(true);
            mCheckButton.setText(R.string.cancel);
        }
        if (mProgressRow != null) mProgressRow.setVisibility(View.VISIBLE);
        if (mUpdateStatus != null) mUpdateStatus.setVisibility(View.GONE);
        if (mUpdateNotesBox != null) mUpdateNotesBox.setVisibility(View.GONE);
        if (mDownloadButton != null) mDownloadButton.setVisibility(View.GONE);
        if (mAssetsButton != null) mAssetsButton.setVisibility(View.GONE);

        mActiveCheckHandle = MinabUpdateChecker.checkCancellable(requireActivity(), true, (latestTag, available) -> {
            mActiveCheckHandle = null;
            if (!isAdded()) return;
            if (mCheckButton != null) {
                mCheckButton.setEnabled(true);
                mCheckButton.setText(R.string.minab_check_update);
            }
            if (mProgressRow != null) mProgressRow.setVisibility(View.GONE);
            renderUpdateState(latestTag, available, true);
            MinabProfileBus.INSTANCE.notifyChanged();
        });
    }

    @Override
    public void onDestroyView() {
        if (mActiveCheckHandle != null) {
            mActiveCheckHandle.cancel();
            mActiveCheckHandle = null;
        }
        super.onDestroyView();
    }

    private void renderUpdateState(String latestTag, boolean available, boolean manual) {
        if (!isAdded() || mUpdateStatus == null) return;
        if (mProgressRow != null) mProgressRow.setVisibility(View.GONE);

        String notes = getContext() != null ? MinabUpdateChecker.getReleaseNotes(requireContext()) : "";
        if (latestTag == null) {
            if (mUpdateBadge != null) mUpdateBadge.setVisibility(View.GONE);
            if (mUpdateNotesBox != null) mUpdateNotesBox.setVisibility(View.GONE);
            if (mDownloadButton != null) mDownloadButton.setVisibility(View.GONE);
            if (mAssetsButton != null) mAssetsButton.setVisibility(View.GONE);
            if (mUpdateCard != null) mUpdateCard.setBackgroundResource(R.drawable.minab_card_bg);
            mUpdateStatus.setBackgroundResource(R.drawable.minab_live_stats_bg);
            if (manual) {
                mUpdateStatus.setText(getString(R.string.minab_update_failed));
                mUpdateStatus.setTextColor(ContextCompat.getColor(requireContext(), R.color.minab_danger));
                mUpdateStatus.setVisibility(View.VISIBLE);
            } else {
                mUpdateStatus.setVisibility(View.GONE);
            }
        } else if (available) {
            if (mUpdateCard != null) {
                mUpdateCard.setBackgroundResource(R.drawable.minab_update_card_available);
            }
            if (mUpdateBadge != null) {
                mUpdateBadge.setText(latestTag);
                mUpdateBadge.setVisibility(View.VISIBLE);
            }
            mUpdateStatus.setText(getString(R.string.minab_about_update_ready, latestTag));
            mUpdateStatus.setBackgroundResource(R.drawable.minab_update_notes_available);
            mUpdateStatus.setTextColor(ContextCompat.getColor(requireContext(), R.color.minab_update_avail_text));
            mUpdateStatus.setVisibility(View.VISIBLE);
            if (mUpdateNotesBox != null && mUpdateNotesBody != null) {
                mUpdateNotesBox.setBackgroundResource(R.drawable.minab_update_notes_available);
                if (mUpdateNotesLabel != null) {
                    mUpdateNotesLabel.setText(R.string.minab_whats_new);
                    mUpdateNotesLabel.setTextColor(ContextCompat.getColor(requireContext(), R.color.minab_update_avail_text));
                }
                mUpdateNotesBody.setText(!notes.isEmpty() ? notes : getString(R.string.minab_update_no_notes));
                mUpdateNotesBox.setVisibility(View.VISIBLE);
            }
            if (mDownloadButton != null) {
                mDownloadButton.setText(getString(R.string.minab_about_download_latest, latestTag));
                mDownloadButton.setVisibility(View.VISIBLE);
            }
            if (mAssetsButton != null) {
                mAssetsButton.setVisibility(View.VISIBLE);
            }
        } else {
            if (mUpdateCard != null) mUpdateCard.setBackgroundResource(R.drawable.minab_update_card_uptodate);
            if (mUpdateBadge != null) {
                mUpdateBadge.setText("✓ " + latestTag);
                mUpdateBadge.setVisibility(View.VISIBLE);
            }
            mUpdateStatus.setText("✓ " + getString(R.string.minab_about_up_to_date, mInstalledVersion));
            mUpdateStatus.setBackgroundResource(R.drawable.minab_update_notes_uptodate);
            mUpdateStatus.setTextColor(ContextCompat.getColor(requireContext(), R.color.minab_update_current_text));
            mUpdateStatus.setVisibility(View.VISIBLE);
            if (mUpdateNotesBox != null && mUpdateNotesBody != null) {
                if (!notes.isEmpty()) {
                    mUpdateNotesBox.setBackgroundResource(R.drawable.minab_update_notes_uptodate);
                    if (mUpdateNotesLabel != null) {
                        mUpdateNotesLabel.setText(R.string.minab_whats_new_installed);
                        mUpdateNotesLabel.setTextColor(ContextCompat.getColor(requireContext(), R.color.minab_update_current_text));
                    }
                    mUpdateNotesBody.setText(notes);
                    mUpdateNotesBox.setVisibility(View.VISIBLE);
                } else {
                    mUpdateNotesBox.setVisibility(View.GONE);
                }
            }
            if (mDownloadButton != null) mDownloadButton.setVisibility(View.GONE);
            if (mAssetsButton != null) mAssetsButton.setVisibility(View.GONE);
        }
    }

    @Override
    public void onClick(View v) {
    }
}
