# Autonomous Drone-Based Aircraft Fuselage Inspection – Unity Simulation

HAVC497 / FENG 497 capstone project, Izmir University of Economics (2026–2027).

A Unity 6 (URP) simulation in which a drone inspects the fuselage of a Q400 aircraft inside a hangar.
The flight is controlled from ROS 2 over ROS-TCP-Connector, detected defects are mapped onto the
aircraft as a 3D digital twin, and an engineer can review and record each defect.

## My contributions (Ece Kabasakal)
- Unity project, hangar scene and Q400 aircraft setup (`Assets/Editor`, `Assets/Scenes`)
- Synthetic damage dataset generator: 6 damage classes, YOLO labels, visibility checks
  (`Assets/Scripts/SyntheticDamageGenerator.cs`)
- 3D digital twin and digital maintenance record (`Assets/Scripts/DigitalTwinViewer.cs`)
- ROS 2 integration and flight tests with the team's inspection package

## Setup
1. Open the project with Unity 6000.6.9f1.
2. Download **HQ Hangar Free** from the Unity Asset Store and import it into `Assets/HQ Hangar Free`
   (not included in this repository because of its licence).
3. Open `Assets/Scenes/HangarScene`.

## Credits
- Q400 aircraft model: "export l" by TonyWony on Sketchfab, licensed under CC BY 4.0.
- HQ Hangar Free: Unity Asset Store (not redistributed).
- Inspection flight scripts (`Assets/Scripts/Inspection`) and the ROS 2 package `hangar_inspection`:
  Berke Barış Yeşiltepe.
- Team: Ece Kabasakal, Berke Barış Yeşiltepe, Tolga Tuna Akpınar, Ege Gündoğdu, Bengü Koşucu,
  Berkant Uzunoluk, Furkan Gürer. Supervisor: Gazihan Alankuş.
