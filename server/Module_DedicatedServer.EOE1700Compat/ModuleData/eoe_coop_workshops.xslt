<?xml version="1.0" encoding="utf-8"?>
<!-- EOE1700 Co-op: workshop fix.
     The game's own workshops (artisans, wood_WorkshopType) produce shields (shield, shield_2..4); in Europe1700 all
     shields in these groups are not for sale (NotMerchandise), so these productions use up raw materials (hardwood, iron)
     and produce NOTHING ("Workshop produces empty items"). This file only removes these production lines. -->
<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
  <xsl:output method="xml" indent="yes"/>
  <xsl:template match="@*|node()">
    <xsl:copy>
      <xsl:apply-templates select="@*|node()"/>
    </xsl:copy>
  </xsl:template>
  <xsl:template match="Production[Outputs/Output and not(Outputs/Output[not(@output='ItemCategory.shield' or @output='ItemCategory.shield_2' or @output='ItemCategory.shield_3' or @output='ItemCategory.shield_4')])]"/>
</xsl:stylesheet>
