#!/usr/bin/env python3
"""Writes content/Rkkf/passers.xml: one hidden encounter for every vanilla player submarine (PasserVisit.cs).
The subs are the game's own files (Content/Submarines), nothing is copied. Run from the repository folder after changing the list."""
# file, tier (the game's own), guards, mechanics, engineers, medics (a captain besides)
SUBS = [
    ("Barsuk", 1, 1, 1, 1, 0), ("Camel", 1, 1, 2, 1, 1), ("Dugong", 1, 1, 1, 1, 1), ("Mule", 1, 1, 1, 1, 0), ("Orca", 1, 1, 2, 1, 1),
    ("Hemulen", 1, 1, 1, 1, 0), ("Venture", 1, 0, 1, 0, 0), ("Selkie", 1, 0, 1, 0, 0),
    ("Azimuth", 2, 2, 1, 1, 0), ("Herja", 2, 2, 2, 1, 1), ("Humpback", 2, 2, 2, 1, 1), ("Orca2", 2, 2, 1, 1, 1), ("R-29", 2, 3, 2, 1, 1),
    ("Typhon", 2, 3, 2, 1, 1), ("Wallaby", 2, 1, 2, 1, 0),
    ("Berilia", 3, 4, 5, 2, 2), ("Kastrull", 3, 4, 3, 2, 1), ("Remora", 3, 4, 3, 2, 1), ("Typhon2", 3, 3, 2, 1, 1), ("Winterhalter", 3, 4, 3, 2, 1),
]
NPCS = [
    ("captain", [("captain", "outpostnpcs1")]),
    ("guard", [("hireablecoalitionsecurityofficer", "outpostnpcs1")]),
    ("mechanic", [("commoner", "outpostnpcs1"), ("hardhatman", "outpostnpcs1"), ("hireablecoalitionmechanic", "outpostnpcs1")]),
    ("engineer", [("hireablecoalitionengineer", "outpostnpcs1")]),
    ("medic", [("hireablecoalitionmedic", "outpostnpcs1")]),
]
out = ['<?xml version="1.0" encoding="utf-8"?>', "<!-- Written by tools/passers.py: do not edit by hand. Ordinary vanilla subs on their way, of no faction (PasserVisit.cs). -->", "<Missions>"]
for name, tier, *crew in SUBS:
    counts = dict(zip(["captain", "guard", "mechanic", "engineer", "medic"], [1, *crew]))
    ident = "ntcspasser" + name.lower().replace("-", "")
    out.append(f'''  <SubmarineEncounterMission type="ntcs_passer" team="FriendlyNPC" identifier="{ident}" tags="ntcspasser" passertier="{tier}" passersub="{name}"
    difficulty="1" commonness="100" reward="0" sonarlabel="submarine" EncounterType="Transport" WinCondition="CrewEliminated" FailureCondition="Never"
    ShouldSubmarineStartHidden="true" IgnoreFactionHostility="true" DenyBoarding="false" ShowStartMessage="false" ShowEndMessage="Never"
    ShowCompletionState="false" ShowOnMap="false" ShowInMenus="false" SonarMarkerBehavior="Hide" CampaignOnly="true">
    <SubmarineTypes>
      <Submarine path="Content/Submarines/{name}.sub" preferreddifficulty="50"/>
    </SubmarineTypes>
    <Characters>''')
    out += [f'      <Character typeidentifier="passer{k}" minamount="{n}" maxamount="{n}"/>' for k, n in counts.items() if n]
    out.append("    </Characters>\n    <CharacterTypes>")
    for kind, people in NPCS:
        if not counts[kind]: continue
        boss = ' iscommander="true"' if kind == "captain" else ""
        out.append(f'      <CharacterType typeidentifier="passer{kind}">')
        out += [f'        <Character identifier="{i}" from="{s}" preferreddifficulty="50"{boss}/>' for i, s in people]
        out.append("      </CharacterType>")
    out.append('''    </CharacterTypes>
    <Icon texture="Content/UI/TalentsIcons4.png" sourcerect="768,768,256,256" color="170,170,170"/>
    <MapIcon texture="Content/Map/MapAtlas.png" sourcerect="57,900,49,95" scale="0.3" rotate="true"/>
    <LocationType from="Any" to="Any"/>
  </SubmarineEncounterMission>''')
out.append("</Missions>\n")
open("content/Rkkf/passers.xml", "w", encoding="utf-8", newline="\n").write("\n".join(out))
print(len(SUBS), "subs")
