# Autonomous Drone-Based Aircraft Fuselage Inspection – Unity Simulation

HAVC497 / FENG 497 capstone project, Izmir University of Economics (2026–2027).

A Unity 6 (URP) simulation in which a drone inspects the fuselage of a Q400 aircraft inside a hangar.
The flight is controlled from ROS 2 running on a Raspberry Pi 4, detected defects are mapped onto the
aircraft as a 3D digital twin, and an engineer can review and record each defect.

## System overview
- **Raspberry Pi 4** (Ubuntu Server 22.04, ROS 2 Humble): runs the team's `hangar_inspection` package
  (flight plan, simulated UWB positioning, image recording, defect mapping) and ROS-TCP-Endpoint on port 10000.
- **Mac with Unity 6**: renders the hangar, aircraft and drone camera; connects to the Pi over Wi-Fi
  through ROS-TCP-Connector.
- After the flight, the Pi writes `defects.json`; Unity reads it to show the digital twin.

## My contributions (Ece Kabasakal)
- Unity project, hangar scene and Q400 aircraft setup (`Assets/Editor`, `Assets/Scenes`)
- Set up ROS 2 Humble and ROS-TCP-Endpoint on the Raspberry Pi 4 and ran the Unity–ROS 2 inspection flights
- Synthetic damage dataset generator: 6 damage classes, YOLO labels, visibility checks
  (`Assets/Scripts/SyntheticDamageGenerator.cs`)
- 3D digital twin and digital maintenance record (`Assets/Scripts/DigitalTwinViewer.cs`)

## Setup
1. Open the project with Unity 6000.6.9f1.
2. Download **HQ Hangar Free** from the Unity Asset Store and import it into `Assets/HQ Hangar Free`
   (not included in this repository because of its licence).
3. Open `Assets/Scenes/HangarScene`.
4. On the Raspberry Pi: `ros2 run ros_tcp_endpoint default_server_endpoint --ros-args -p ROS_IP:=0.0.0.0`
   and `ros2 launch hangar_inspection unity.launch.py`, then press Play in Unity.
5. Digital twin only (no Pi needed): copy a flight folder into `InspectionRuns/`, add the
   Digital Twin Viewer component to an empty GameObject and press Play.

## Credits
- Q400 aircraft model: "export l" by TonyWony on Sketchfab, licensed under CC BY 4.0.
- HQ Hangar Free: Unity Asset Store (not redistributed).
- Inspection flight scripts (`Assets/Scripts/Inspection`) and the ROS 2 package `hangar_inspection`:
  Berke Barış Yeşiltepe.
- Team: Ece Kabasakal, Berke Barış Yeşiltepe, Tolga Tuna Akpınar, Ege Gündoğdu, Bengü Koşucu,
  Berkant Uzunoluk, Furkan Gürer. Supervisor: Gazihan Alankuş.
