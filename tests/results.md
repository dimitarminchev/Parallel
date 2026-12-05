# Test results

Run on 2026-12-05 at 15:19 (UTC+02:00) with `dotnet test tests -c Release` (.NET SDK 11.0.100, Windows 11, net10.0).

**Result: passed.** 165 of 165 tests passed, 0 failed, 0 skipped. The run took about 4 seconds.

See also [Install tests](#install-tests) below: the release packages installed on real devices.

## By folder

| Folder | Class | Tests | Passed | Failed | Time (ms) |
|---|---|---:|---:|---:|---:|
| Shared | ProtocolTests | 3 | 3 | 0 | 44 |
| Shared | MessagesTests | 25 | 25 | 0 | 48 |
| Shared | PacketTests | 13 | 13 | 0 | 44 |
| Shared | NetworkingTests | 10 | 10 | 0 | 183 |
| Server | ServerOptionsTests | 15 | 15 | 0 | 44 |
| Server | RoomRelayTests | 17 | 17 | 0 | 1071 |
| Server | ServerIntegrationTests | 6 | 6 | 0 | 1927 |
| Client | ConferenceClientTests | 8 | 8 | 0 | 2898 |
| Client | ClientModelTests | 12 | 12 | 0 | 64 |
| Client | MediaPipelineTests | 12 | 12 | 0 | 286 |
| Client | MediaTests | 3 | 3 | 0 | 93 |
| Builds | ProjectStructureTests | 23 | 23 | 0 | 186 |
| Builds | ReleasePackageTests | 18 | 18 | 0 | 1828 |
| **Total** | | **165** | **165** | **0** | |

## Slowest tests

| Test | Time (ms) |
|---|---:|
| ConferenceClientTests.Connecting_to_a_closed_port_fails | 2165 |
| ServerIntegrationTests.Camera_video_only_reaches_subscribers_and_source_id_is_stamped_by_server | 1032 |
| ReleasePackageTests.Checksums_list_every_package_and_match | 674 |
| RoomRelayTests.Subscribing_to_yourself_is_ignored | 507 |
| ConferenceClientTests.Media_speaker_and_keyframe_events_are_raised | 468 |

## All tests

### Shared / ProtocolTests

| Test | Result | Time (ms) |
|---|---|---:|
| Oversized_length_is_rejected | ✅ Passed | 11 |
| Packets_round_trip_through_a_stream | ✅ Passed | 24 |
| Queue_drains_by_priority_and_drops_oldest_when_full | ✅ Passed | 9 |

### Shared / MessagesTests

| Test | Result | Time (ms) |
|---|---|---:|
| Audio_format_is_20ms_of_16kHz_mono_pcm16 | ✅ Passed | 0 |
| Empty_media_state_body_means_none | ✅ Passed | 0 |
| Hello_carries_protocol_version_room_and_name | ✅ Passed | 0 |
| IdList_round_trips(type: ActiveSpeakers) | ✅ Passed | 2 |
| IdList_round_trips(type: SubscribeCameras) | ✅ Passed | 7 |
| IdList_with_a_bad_count_is_rejected(count: -1) | ✅ Passed | 0 |
| IdList_with_a_bad_count_is_rejected(count: 1000) | ✅ Passed | 0 |
| KeyFrameRequest_is_an_empty_control_packet | ✅ Passed | 0 |
| MediaState_round_trips(flags: Microphone \| Camera \| ScreenShare \| Recording) | ✅ Passed | 0 |
| MediaState_round_trips(flags: Microphone \| Camera) | ✅ Passed | 2 |
| MediaState_round_trips(flags: None) | ✅ Passed | 0 |
| Packets_use_the_expected_send_lane(type: Audio, lane: Audio) | ✅ Passed | 0 |
| Packets_use_the_expected_send_lane(type: CameraFrame, lane: Camera) | ✅ Passed | 3 |
| Packets_use_the_expected_send_lane(type: Chat, lane: Control) | ✅ Passed | 0 |
| Packets_use_the_expected_send_lane(type: KeyFrameRequest, lane: Control) | ✅ Passed | 0 |
| Packets_use_the_expected_send_lane(type: MediaState, lane: Control) | ✅ Passed | 0 |
| Packets_use_the_expected_send_lane(type: ScreenFrame, lane: Screen) | ✅ Passed | 0 |
| ParticipantJoined_is_stamped_with_the_participant_id | ✅ Passed | 0 |
| ParticipantLeft_has_an_empty_body_and_the_source_id | ✅ Passed | 7 |
| Ping_and_pong_carry_the_timestamp | ✅ Passed | 2 |
| Text_round_trips(type: Chat, text: "") | ✅ Passed | 0 |
| Text_round_trips(type: Chat, text: "Hello, everyone!") | ✅ Passed | 10 |
| Text_round_trips(type: Error, text: "Room id must be 1-64 characters.") | ✅ Passed | 0 |
| Welcome_keeps_participant_order_flags_and_unicode_names | ✅ Passed | 10 |
| Welcome_with_no_participants_round_trips | ✅ Passed | 2 |

### Shared / PacketTests

| Test | Result | Time (ms) |
|---|---|---:|
| Audio_codec_round_trips_and_the_level_can_be_peeked | ✅ Passed | 3 |
| Audio_level_of_a_truncated_body_is_zero | ✅ Passed | 0 |
| Builder_and_reader_round_trip_every_primitive | ✅ Passed | 1 |
| Builder_writes_the_9_byte_header | ✅ Passed | 2 |
| Camera_frame_codec_round_trips | ✅ Passed | 9 |
| Pooled_packet_stays_usable_until_the_last_reference_is_released | ✅ Passed | 2 |
| Releasing_too_often_throws | ✅ Passed | 0 |
| Reserved_space_can_be_patched_later | ✅ Passed | 3 |
| Screen_delta_frame_is_not_a_keyframe | ✅ Passed | 3 |
| Screen_frame_codec_round_trips_tiles | ✅ Passed | 10 |
| Screen_tile_longer_than_the_body_is_rejected | ✅ Passed | 7 |
| Source_id_can_be_restamped_without_touching_the_body | ✅ Passed | 3 |
| Strings_longer_than_65535_utf8_bytes_are_truncated | ✅ Passed | 0 |

### Shared / NetworkingTests

| Test | Result | Time (ms) |
|---|---|---:|
| Connection_closed_inside_a_body_throws | ✅ Passed | 7 |
| Connection_closed_inside_a_header_throws | ✅ Passed | 1 |
| Dequeue_honours_cancellation | ✅ Passed | 106 |
| Enqueue_after_complete_releases_the_packet | ✅ Passed | 0 |
| Negative_length_is_rejected | ✅ Passed | 11 |
| Packet_with_an_empty_body_is_read | ✅ Passed | 0 |
| Packets_are_reassembled_from_one_byte_reads | ✅ Passed | 1 |
| Queue_counts_packets_per_lane | ✅ Passed | 6 |
| Queue_drains_lanes_in_priority_order | ✅ Passed | 2 |
| Waiting_dequeue_wakes_up_when_a_packet_arrives | ✅ Passed | 49 |

### Server / ServerOptionsTests

| Test | Result | Time (ms) |
|---|---|---:|
| All_options_are_parsed | ✅ Passed | 13 |
| Invalid_arguments_return_null(args: ["--bind", "not-an-ip"]) | ✅ Passed | 0 |
| Invalid_arguments_return_null(args: ["--help"]) | ✅ Passed | 0 |
| Invalid_arguments_return_null(args: ["--port", "-1"]) | ✅ Passed | 0 |
| Invalid_arguments_return_null(args: ["--port", "65536"]) | ✅ Passed | 0 |
| Invalid_arguments_return_null(args: ["--port", "abc"]) | ✅ Passed | 0 |
| Invalid_arguments_return_null(args: ["--port"]) | ✅ Passed | 0 |
| Invalid_arguments_return_null(args: ["--speakers", "-3"]) | ✅ Passed | 0 |
| Invalid_arguments_return_null(args: ["--speakers", "0"]) | ✅ Passed | 0 |
| Invalid_arguments_return_null(args: ["--unknown"]) | ✅ Passed | 0 |
| Invalid_arguments_return_null(args: ["5050"]) | ✅ Passed | 0 |
| IPv6_bind_address_is_accepted | ✅ Passed | 5 |
| Linux_service_default_arguments_are_valid | ✅ Passed | 9 |
| No_arguments_give_the_defaults | ✅ Passed | 18 |
| Options_can_come_in_any_order | ✅ Passed | 0 |

### Server / RoomRelayTests

| Test | Result | Time (ms) |
|---|---|---:|
| Chat_larger_than_8_KB_is_dropped | ✅ Passed | 25 |
| Chat_reaches_everyone_else_in_the_room_but_not_the_sender | ✅ Passed | 204 |
| Empty_room_or_name_is_rejected(room: "", name: "Ada") | ✅ Passed | 3 |
| Empty_room_or_name_is_rejected(room: "r", name: "   ") | ✅ Passed | 3 |
| Empty_room_or_name_is_rejected(room: "r", name: "") | ✅ Passed | 48 |
| Every_participant_gets_a_unique_id | ✅ Passed | 13 |
| First_packet_must_be_hello | ✅ Passed | 6 |
| Media_state_is_broadcast_and_shown_to_late_joiners | ✅ Passed | 9 |
| Names_and_rooms_are_trimmed | ✅ Passed | 3 |
| Names_longer_than_64_characters_are_rejected | ✅ Passed | 4 |
| Ping_is_answered_with_a_pong_carrying_the_same_timestamp | ✅ Passed | 4 |
| Room_and_participant_counts_follow_joins_and_leaves | ✅ Passed | 22 |
| Room_names_are_case_insensitive | ✅ Passed | 5 |
| Screen_frames_go_to_everyone_without_subscribing | ✅ Passed | 207 |
| Subscribing_to_yourself_is_ignored | ✅ Passed | 507 |
| Traffic_counters_grow | ✅ Passed | 6 |
| Wrong_protocol_version_is_rejected | ✅ Passed | 3 |

### Server / ServerIntegrationTests

| Test | Result | Time (ms) |
|---|---|---:|
| Bad_handshake_is_rejected_with_error | ✅ Passed | 6 |
| Camera_video_only_reaches_subscribers_and_source_id_is_stamped_by_server | ✅ Passed | 1032 |
| Late_joiner_triggers_keyframe_request_to_screen_sharer | ✅ Passed | 210 |
| Only_active_speakers_are_forwarded | ✅ Passed | 312 |
| Participants_see_each_other_join_and_leave | ✅ Passed | 8 |
| Rooms_are_isolated | ✅ Passed | 359 |

### Client / ConferenceClientTests

| Test | Result | Time (ms) |
|---|---|---:|
| Connect_returns_the_welcome_and_sets_the_identity | ✅ Passed | 6 |
| Connecting_to_a_closed_port_fails | ✅ Passed | 2165 |
| Join_chat_media_state_and_leave_events_are_raised | ✅ Passed | 37 |
| Media_speaker_and_keyframe_events_are_raised | ✅ Passed | 468 |
| Rejected_handshake_throws_with_the_server_reason | ✅ Passed | 3 |
| Sending_after_dispose_releases_the_packet | ✅ Passed | 6 |
| Sent_packets_reach_other_participants | ✅ Passed | 6 |
| Server_shutdown_raises_disconnected_once | ✅ Passed | 208 |

### Client / ClientModelTests

| Test | Result | Time (ms) |
|---|---|---:|
| Acquired_frame_survives_being_replaced | ✅ Passed | 1 |
| Changing_flags_notifies_the_derived_properties_once | ✅ Passed | 1 |
| Chat_header_shows_the_sender_and_time | ✅ Passed | 0 |
| Initials_come_from_the_first_and_last_name(name: "  spaced   out  ", expected: "SO") | ✅ Passed | 0 |
| Initials_come_from_the_first_and_last_name(name: "", expected: "?") | ✅ Passed | 0 |
| Initials_come_from_the_first_and_last_name(name: "ada", expected: "A") | ✅ Passed | 0 |
| Initials_come_from_the_first_and_last_name(name: "Dimitar Minchev", expected: "DM") | ✅ Passed | 0 |
| Initials_come_from_the_first_and_last_name(name: "Grace Brewster Murray Hopper", expected: "GH") | ✅ Passed | 0 |
| Local_participant_is_marked_you_and_owns_local_video_sources | ✅ Passed | 0 |
| Remote_participant_gets_decoders | ✅ Passed | 7 |
| Speaking_notifies_only_on_change | ✅ Passed | 1 |
| Video_source_publishes_and_clears_frames | ✅ Passed | 54 |

### Client / MediaPipelineTests

| Test | Result | Time (ms) |
|---|---|---:|
| A_corrupt_camera_frame_does_not_stop_the_decoder | ✅ Passed | 131 |
| Camera_packets_are_decoded_into_the_camera_source | ✅ Passed | 35 |
| Grid_of_nothing_is_empty | ✅ Passed | 2 |
| Grid_places_every_tile_inside_the_bounds_without_overlap(count: 1) | ✅ Passed | 0 |
| Grid_places_every_tile_inside_the_bounds_without_overlap(count: 16) | ✅ Passed | 0 |
| Grid_places_every_tile_inside_the_bounds_without_overlap(count: 2) | ✅ Passed | 0 |
| Grid_places_every_tile_inside_the_bounds_without_overlap(count: 4) | ✅ Passed | 2 |
| Grid_places_every_tile_inside_the_bounds_without_overlap(count: 7) | ✅ Passed | 0 |
| Recorder_writes_one_video_frame_per_audio_tick | ✅ Passed | 23 |
| Screen_packets_are_decoded_and_stop_clears_the_screen | ✅ Passed | 15 |
| Tile_with_video_fills_it_and_speaking_adds_a_green_border | ✅ Passed | 77 |
| Tile_without_video_draws_the_initials_placeholder | ✅ Passed | 1 |

### Client / MediaTests

| Test | Result | Time (ms) |
|---|---|---:|
| Avi_writer_produces_valid_riff_with_index | ✅ Passed | 6 |
| Decoder_ignores_deltas_until_keyframe | ✅ Passed | 4 |
| Screen_encoder_sends_keyframe_then_only_dirty_tiles_and_decoder_reconstructs | ✅ Passed | 83 |

### Builds / ProjectStructureTests

| Test | Result | Time (ms) |
|---|---|---:|
| Android_signing_keys_are_not_committed | ✅ Passed | 1 |
| Client_files_compiled_into_the_tests_exist_and_do_not_use_maui | ✅ Passed | 4 |
| Client_targets_android_and_windows_and_the_server_is_portable | ✅ Passed | 1 |
| Debian_maintainer_scripts_are_posix_shell_with_unix_line_endings(script: "postinst") | ✅ Passed | 1 |
| Debian_maintainer_scripts_are_posix_shell_with_unix_line_endings(script: "postrm") | ✅ Passed | 7 |
| Debian_maintainer_scripts_are_posix_shell_with_unix_line_endings(script: "prerm") | ✅ Passed | 1 |
| Default_service_arguments_are_accepted_by_the_server | ✅ Passed | 1 |
| Every_icon_used_by_the_client_has_an_svg | ✅ Passed | 100 |
| Icon_files_are_valid_svg | ✅ Passed | 33 |
| Release_script_takes_the_version_from_the_client_project | ✅ Passed | 24 |
| Release_sources_exist(file: "build-releases.ps1") | ✅ Passed | 5 |
| Release_sources_exist(file: "linux/parallel-server.default") | ✅ Passed | 0 |
| Release_sources_exist(file: "linux/parallel-server.service") | ✅ Passed | 0 |
| Release_sources_exist(file: "linux/postinst") | ✅ Passed | 1 |
| Release_sources_exist(file: "linux/postrm") | ✅ Passed | 0 |
| Release_sources_exist(file: "linux/prerm") | ✅ Passed | 1 |
| Release_sources_exist(file: "readme.md") | ✅ Passed | 0 |
| Release_sources_exist(file: "windows/install.cmd") | ✅ Passed | 0 |
| Release_sources_exist(file: "windows/install.ps1") | ✅ Passed | 0 |
| Release_sources_exist(file: "windows/uninstall.ps1") | ✅ Passed | 0 |
| Removed_projects_stay_removed | ✅ Passed | 0 |
| Solution_contains_exactly_the_four_projects_and_they_exist | ✅ Passed | 6 |
| Systemd_unit_starts_the_installed_binary_with_the_configured_arguments | ✅ Passed | 1 |

### Builds / ReleasePackageTests

| Test | Result | Time (ms) |
|---|---|---:|
| Android_package_is_a_signed_apk | ✅ Passed | 17 |
| Checksums_list_every_package_and_match | ✅ Passed | 674 |
| Debian_control_files_describe_the_package(arch: "amd64") | ✅ Passed | 305 |
| Debian_control_files_describe_the_package(arch: "arm64") | ✅ Passed | 337 |
| Debian_package_is_well_formed(arch: "amd64", elfMachine: 62) | ✅ Passed | 171 |
| Debian_package_is_well_formed(arch: "arm64", elfMachine: 183) | ✅ Passed | 200 |
| Package_exists_for_the_current_version(name: "parallel-client-1.0-android.apk") | ✅ Passed | 0 |
| Package_exists_for_the_current_version(name: "parallel-client-1.0-windows-arm64.exe") | ✅ Passed | 6 |
| Package_exists_for_the_current_version(name: "parallel-client-1.0-windows-x64.exe") | ✅ Passed | 0 |
| Package_exists_for_the_current_version(name: "parallel-server-1.0-linux-amd64.deb") | ✅ Passed | 0 |
| Package_exists_for_the_current_version(name: "parallel-server-1.0-linux-arm64.deb") | ✅ Passed | 0 |
| Package_exists_for_the_current_version(name: "parallel-server-1.0-windows-arm64.exe") | ✅ Passed | 0 |
| Package_exists_for_the_current_version(name: "parallel-server-1.0-windows-x64.exe") | ✅ Passed | 0 |
| Releases_folder_holds_only_packages_and_their_sources | ✅ Passed | 3 |
| Windows_installer_is_a_self_extracting_executable(app: "client", arch: "arm64") | ✅ Passed | 43 |
| Windows_installer_is_a_self_extracting_executable(app: "client", arch: "x64") | ✅ Passed | 49 |
| Windows_installer_is_a_self_extracting_executable(app: "server", arch: "arm64") | ✅ Passed | 11 |
| Windows_installer_is_a_self_extracting_executable(app: "server", arch: "x64") | ✅ Passed | 11 |

To run them again: `dotnet test tests -c Release`. See [readme.md](readme.md) for details.

## Install tests

Run on 2026-12-05, 15:30–15:58 (UTC+02:00), with the packages in `releases/` (`SHA256SUMS.txt`: all 7 files OK).

| Package | Installed on | Install | Test | Result |
|---|---|---|---|---|
| `parallel-server-1.0-windows-arm64.exe` | Windows 11 ARM64 (Surface Laptop) | ⚠️ See issues 1–2 | Smoke test on port 5051: 11 of 11 | ✅ Works |
| `parallel-client-1.0-windows-arm64.exe` | Windows 11 ARM64 | ⚠️ See issues 1–2 | Starts and opens the *Parallel* window, no errors in the event log | ✅ Works |
| `parallel-server-1.0-linux-arm64.deb` | WSL 2, Ubuntu 26.04.1 LTS (arm64, systemd) | ✅ `apt install` | Service enabled and active on 5050; smoke test 11 of 11; starts again after WSL restarts | ✅ Works |
| `parallel-client-1.0-android.apk` | Samsung Galaxy S25 (SM-S931B), Android 17, arm64-v8a | ✅ `adb install` | Starts at the lobby, no crashes; joined room `team` over Wi-Fi and turned camera and microphone on | ✅ Works |

The x64 Windows installers and the amd64 `.deb` were not installed, because this PC is ARM64.

### Windows install details

- Both packages install per user to `%LOCALAPPDATA%\Programs\Parallel` (725 files) and `...\Parallel Server` (3 files).
- Each adds an entry in *Settings → Apps* (version 1.0) and shortcuts in the Start menu and on the desktop.

### Smoke test (both servers)

A small protocol client connected two participants to the installed server and checked these 11 steps:

1. TCP connect
2. Hello → Welcome
3. The second participant sees the first
4. The first participant is told about the join
5. Chat is relayed with the sender's id
6. Media state is broadcast
7. Ping → Pong
8. A camera frame reaches a subscriber
9. Audio is forwarded
10. Leaving is announced
11. A wrong protocol version is rejected

The server logged each join and leave.

### Phone end-to-end test

- The installed Windows server ran on port 5050. The phone joined from `192.168.1.5` to the PC's Wi-Fi address `192.168.1.6:5050`.
- A participant on the PC in room `team` received:
  - `ParticipantJoined` for "Minchev Galaxy S25"
  - `MediaState` changes to *Camera*, then *Microphone, Camera*
  - `ActiveSpeakers`
- The phone left the meeting cleanly. The Android crash log stayed empty.

### Issues found

1. **`Setup.exe /Q` (silent install) did nothing.** It exited with code 0 after about 1.5 seconds without unpacking or installing anything, even with `/T:<folder>`. Unpacking only (`/T:<folder> /C`) worked, so the packages were installed by running the unpacked `install.cmd -Quiet`, which is what Setup runs. This was seen when Setup was started from a script. A normal double-click was not tried.
2. **The installer fails when started from PowerShell 7.** `install.cmd` starts Windows PowerShell 5.1, which inherits PowerShell 7's `PSModulePath`. `Import-PowerShellDataFile` is then not found, and `install.ps1` stops with exit code 1 before installing anything. Starting it from Explorer works. Fix: clear `PSModulePath` in `install.cmd` before calling `powershell.exe` (the uninstall command needs the same fix).
3. **Not a product bug:** WSL did not forward `localhost:5050` to Windows, so the WSL server was tested at the WSL address `172.29.130.140:5050`.
