#!/usr/bin/env python3
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
"""Generate schema/fathom-openldap.ldif from schema/fathom-adlds.ldif.

The two directories Fathom supports spell a schema differently and must not drift, so one is written and the
other is derived. Run this after any change to the AD LDS file; the result is committed, not built.
"""
import re
import pathlib

ROOT = pathlib.Path(__file__).resolve().parent.parent / "src" / "Fathom.Snmp.Ldap" / "schema"
SYNTAX = {
    "2.5.5.12": ("1.3.6.1.4.1.1466.115.121.1.15", "caseIgnoreMatch", "caseIgnoreSubstringsMatch"),
    "2.5.5.9": ("1.3.6.1.4.1.1466.115.121.1.27", "integerMatch", None),
    "2.5.5.8": ("1.3.6.1.4.1.1466.115.121.1.7", "booleanMatch", None),
}

# REUSE-IgnoreStart (the licence header the generated file carries)
HEADER = """# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
# Fathom's attributes and classes for OpenLDAP (and any server that takes cn=config schema).
#
# GENERATED from schema/fathom-adlds.ldif by tools/generate-openldap-schema.py -- do not edit by hand. The
# two directories Fathom supports must agree about what its own words are, so one file is written and the
# other is derived from it.
#
# BEFORE YOU IMPORT. Replace the OID arc 1.3.6.1.4.1.99999 with your own Private Enterprise Number
# (https://www.iana.org/assignments/enterprise-numbers). An OID you do not own will collide with whoever does.
#
# HOW TO IMPORT:
#   ldapadd -Y EXTERNAL -H ldapi:/// -f fathom-openldap.ldif
#
# CONFIDENTIALITY. fathomAuthPassword, fathomPrivPassword, fathomAuthKey, fathomPrivKey and fathomCommunity
# carry secrets. OpenLDAP has no equivalent of AD's confidential-attribute flag, so the equivalent protection
# is an ACL: grant read on them to the account Fathom binds as and to nobody else, e.g.
#
#   olcAccess: to attrs=fathomAuthPassword,fathomPrivPassword,fathomAuthKey,fathomPrivKey,fathomCommunity
#     by dn.exact="cn=fathom,ou=Service,dc=example,dc=com" read
#     by * none
#
# Read them over StartTLS or LDAPS; the default in Fathom.Snmp.Ldap is StartTLS and a cleartext bind with a
# password is refused.

dn: cn=fathom,cn=schema,cn=config
objectClass: olcSchemaConfig
cn: fathom
"""
# REUSE-IgnoreEnd


def quote(text: str) -> str:
    return text.replace("'", "''")


def main() -> None:
    source = (ROOT / "fathom-adlds.ldif").read_text()
    attributes, classes = [], []
    for block in source.split("\n\n"):
        field = dict(re.findall(r"^([A-Za-z]+): (.*)$", block, re.M))
        if "objectClass: attributeSchema" in block:
            syntax, equality, substr = SYNTAX[field["attributeSyntax"]]
            parts = [f"( {field['attributeId']} NAME '{field['lDAPDisplayName']}'"]
            if field.get("adminDescription"):
                parts.append(f"  DESC '{quote(field['adminDescription'])}'")
            parts.append(f"  EQUALITY {equality}")
            if substr:
                parts.append(f"  SUBSTR {substr}")
            parts.append(f"  SYNTAX {syntax}")
            if field.get("isSingleValued") == "TRUE":
                parts.append("  SINGLE-VALUE")
            parts.append("  )")
            attributes.append("olcAttributeTypes: " + "\n ".join(parts))
        elif "objectClass: classSchema" in block:
            may = re.findall(r"^mayContain: (.*)$", block, re.M)
            kind = "STRUCTURAL" if field.get("objectClassCategory") == "1" else "AUXILIARY"
            parts = [f"( {field['governsId']} NAME '{field['lDAPDisplayName']}'"]
            if field.get("adminDescription"):
                parts.append(f"  DESC '{quote(field['adminDescription'])}'")
            parts.append(f"  SUP top {kind}")
            if kind == "STRUCTURAL":
                parts.append("  MUST ( cn )")
            if may:
                parts.append("  MAY ( " + " $ ".join(may) + " )")
            parts.append("  )")
            classes.append("olcObjectClasses: " + "\n ".join(parts))

    (ROOT / "fathom-openldap.ldif").write_text(HEADER + "\n".join(attributes) + "\n" + "\n".join(classes) + "\n")
    print(f"{len(attributes)} attributes, {len(classes)} classes")


if __name__ == "__main__":
    main()
